$dir = "E:\My Summer Car\mysummercar_Data\Managed"
$onResolve = [System.ResolveEventHandler]{
    param($sender, $args)
    $name = ($args.Name -split ',')[0].Trim()
    $path = Join-Path $dir ($name + '.dll')
    if (Test-Path $path) { return [System.Reflection.Assembly]::ReflectionOnlyLoadFrom($path) }
    return $null
}
[System.AppDomain]::CurrentDomain.add_ReflectionOnlyAssemblyResolve($onResolve)
Get-ChildItem $dir -Filter *.dll | ForEach-Object {
    try { [System.Reflection.Assembly]::ReflectionOnlyLoadFrom($_.FullName) | Out-Null } catch {}
}

$msc = [System.Reflection.Assembly]::ReflectionOnlyLoadFrom((Join-Path $dir 'MSCLoader.dll'))
$types = $msc.GetTypes()

function Dump-Type($name) {
    $t = $types | Where-Object { $_.FullName -eq $name }
    if ($t -eq $null) { "=== $name NOT FOUND"; return }
    "=== $name (base: $($t.BaseType.FullName))"
    "  -- abstract/virtual members to override:"
    $t.GetMethods() | Where-Object { $_.IsVirtual -and $_.DeclaringType -eq $t } | ForEach-Object {
        $ps = ($_.GetParameters() | ForEach-Object { "$($_.ParameterType.Name) $($_.Name)" }) -join ', '
        "    $($_.ReturnType.Name) $($_.Name)($ps)"
    }
    "  -- properties:"
    $t.GetProperties() | ForEach-Object { "    $($_.PropertyType.Name) $($_.Name) { $(if ($_.CanRead) {'get; '})$(if ($_.CanWrite) {'set;'}) }" }
    "  -- static methods:"
    $t.GetMethods() | Where-Object { $_.IsStatic -and $_.DeclaringType -eq $t -and -not $_.IsSpecialName } | ForEach-Object {
        $ps = ($_.GetParameters() | ForEach-Object { "$($_.ParameterType.Name) $($_.Name)" }) -join ', '
        "    static $($_.ReturnType.Name) $($_.Name)($ps)"
    }
    "  -- ctors:"
    $t.GetConstructors() | ForEach-Object {
        $ps = ($_.GetParameters() | ForEach-Object { "$($_.ParameterType.Name) $($_.Name)" }) -join ', '
        "    .ctor($ps)"
    }
}

Dump-Type 'MSCLoader.Mod'
Dump-Type 'MSCLoader.Keybind'
Dump-Type 'MSCLoader.ModConsole'
Dump-Type 'MSCLoader.ModSettings'
Dump-Type 'MSCLoader.ModUI'
