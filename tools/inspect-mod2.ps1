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

$t = $msc.GetType('MSCLoader.Mod')
"=== ALL public methods of Mod (incl. inherited):"
$t.GetMethods() | Sort-Object Name | ForEach-Object { "  $($_.DeclaringType.Name) :: $($_.Name)" } | Get-Unique

"=== Game enum:"
$g = $msc.GetType('MSCLoader.Game')
if ($g) { [System.Enum]::GetNames($g) -join ', ' }

"=== Types in MSCLoader containing 'Settings':"
$msc.GetTypes() | Where-Object { $_.Name -match 'Settings' } | ForEach-Object { $_.FullName }
