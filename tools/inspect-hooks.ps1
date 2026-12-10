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

"=== Все типы MSCLoader:"
$msc.GetTypes() | Sort-Object FullName | ForEach-Object { $_.FullName } | Out-File -Encoding utf8 "E:\MysumerMulti\tools\mscloader-types.txt"
Get-Content "E:\MysumerMulti\tools\mscloader-types.txt" | Select-String -Pattern 'Caller|Loader|Hook|Update|Settings$'

"=== Settings static methods:"
$s = $msc.GetType('MSCLoader.Settings')
if ($s) {
  $s.GetMethods() | Where-Object { $_.IsStatic } | ForEach-Object { "  $($_.Name)" } | Get-Unique
}

"=== ModCaller-like methods (invoke hooks):"
$msc.GetTypes() | ForEach-Object {
  $_.GetMethods() | Where-Object { $_.Name -match 'OnLoad|OnMenuLoad|OnUpdate|CallOnLoad|CallMethod' } | ForEach-Object { "$($_.DeclaringType.Name) :: $($_.Name)" }
} | Get-Unique
