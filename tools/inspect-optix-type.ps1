<#
.SYNOPSIS
  Fast reflection lookup for any FactoryTalk Optix 1.4.0.938 .NET type or enum.
.EXAMPLE
  powershell -File tools/inspect-optix-type.ps1 LinearGauge
  powershell -File tools/inspect-optix-type.ps1 MicroController
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$Pattern
)

$ErrorActionPreference = "Stop"
$studioRoot = "D:\MYSOFTWAREOFtechnology\OPtixOFLuoKEWeiER\Studio 1.4.0.938"
$dotnet     = Join-Path $studioRoot "Tools\DotNetSdk\dotnet.exe"

if (-not (Test-Path $dotnet)) {
    throw "Optix bundled dotnet.exe not found at $dotnet"
}

$dlls = @(
    (Join-Path $studioRoot "Bindings\Net\3.0.1.81\Win32_x64\UAManagedCoreCommon.dll"),
    (Join-Path $studioRoot "Bindings\Net\3.0.1.81\Win32_x64\UAManagedCore.dll")
) + (Get-ChildItem (Join-Path $studioRoot "Modules\FTOptix.*.Net") -Recurse -Filter "FTOptix.*.Net.dll" | Select-Object -ExpandProperty FullName) + @(
    (Join-Path $studioRoot "Modules\FTOptix.NetLogic\3.0.0.98\Any\FTOptix.NetLogic.dll")
)

$cacheDir = Join-Path $env:TEMP "optix_14_inspector"
New-Item -ItemType Directory -Force -Path $cacheDir | Out-Null

$csFile   = Join-Path $cacheDir "Program.cs"
$projFile = Join-Path $cacheDir "inspect.csproj"
$exeDll   = Join-Path $cacheDir "bin\Release\net6.0\inspect.dll"

if (-not (Test-Path $exeDll)) {
    $code = @'
using System;
using System.Linq;
using System.Reflection;

class Inspector {
    static void Main(string[] args) {
        string pattern = args[0];
        var asms = args.Skip(1).Distinct(StringComparer.OrdinalIgnoreCase).Select(p => {
            try { return Assembly.LoadFrom(p); } catch { return null; }
        }).Where(a => a != null).ToArray();

        var matches = asms.SelectMany(a => {
            try { return a.GetTypes(); } catch { return Array.Empty<Type>(); }
        }).Where(t => t.IsPublic && (t.Name.Equals(pattern, StringComparison.OrdinalIgnoreCase) || t.FullName.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0))
          .OrderBy(t => t.Name.Equals(pattern, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
          .ThenBy(t => t.FullName)
          .Take(8)
          .ToArray();

        if (matches.Length == 0) { Console.WriteLine("No types matched: " + pattern); return; }

        foreach (var t in matches) {
            Console.WriteLine($"=== {t.FullName} : {t.BaseType?.Name} ({t.Assembly.GetName().Name}) ===");
            if (t.IsEnum) {
                Console.WriteLine("  values: " + string.Join(", ", Enum.GetNames(t).Select(n => $"{n}={(int)Enum.Parse(t, n)}")));
                continue;
            }
            foreach (var c in t.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
                Console.WriteLine($"  ctor({string.Join(", ", c.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name))})");
            foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).OrderBy(x => x.Name))
                Console.WriteLine($"  prop {p.PropertyType.Name} {p.Name}");
            foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).OrderBy(x => x.Name).Take(25))
                Console.WriteLine($"  field {f.FieldType.Name} {f.Name}");
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Where(x => !x.IsSpecialName).OrderBy(x => x.Name))
                Console.WriteLine($"  meth {(m.IsStatic ? "static " : "")}{m.ReturnType.Name} {m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name))})");
        }
    }
}
'@
    Set-Content -Path $csFile -Value $code -Encoding UTF8
    Set-Content -Path $projFile -Value '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net6.0</TargetFramework></PropertyGroup></Project>' -Encoding UTF8
    & $dotnet build $projFile -c Release --nologo -v quiet
}

& $dotnet $exeDll $Pattern @dlls
