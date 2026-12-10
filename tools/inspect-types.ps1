$dir = "E:\My Summer Car\mysummercar_Data\Managed"

# Разрешение зависимостей в reflection-only контексте
$onResolve = [System.ResolveEventHandler]{
    param($sender, $args)
    $name = ($args.Name -split ',')[0].Trim()
    $path = Join-Path $dir ($name + '.dll')
    if (Test-Path $path) { return [System.Reflection.Assembly]::ReflectionOnlyLoadFrom($path) }
    return $null
}
[System.AppDomain]::CurrentDomain.add_ReflectionOnlyAssemblyResolve($onResolve)

$ac = [System.Reflection.Assembly]::ReflectionOnlyLoadFrom((Join-Path $dir 'Assembly-CSharp.dll'))
$pm = [System.Reflection.Assembly]::ReflectionOnlyLoadFrom((Join-Path $dir 'PlayMaker.dll'))

try {
    $types = $ac.GetTypes()
} catch [System.Reflection.ReflectionTypeLoadException] {
    $types = $_.Exception.Types | Where-Object { $_ -ne $null }
    "LOAD FAILURES: $($_.Exception.LoaderExceptions.Count) (игнорируем)"
}
"TOTAL TYPES: $($types.Count)"
""
"=== Types matching money/wallet/cash ==="
$types | Where-Object { $_.Name -match 'money|wallet|cash|markka' } | ForEach-Object { $_.FullName }
""
"=== Types matching time/clock/sun/day ==="
$types | Where-Object { $_.Name -match '^(Sun|Clock|Time|Calendar|Day|GlobalTime|GameTime)' } | ForEach-Object { $_.FullName }
""
"=== Types matching player/vital/stat ==="
$types | Where-Object { $_.Name -match '^(Player|Character|Vitals|Stats|Status|Needs)' } | ForEach-Object { $_.FullName }
