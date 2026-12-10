$dir = "E:\My Summer Car\mysummercar_Data\Managed"
$onResolve = [System.ResolveEventHandler]{
    param($sender, $args)
    $name = ($args.Name -split ',')[0].Trim()
    $path = Join-Path $dir ($name + '.dll')
    if (Test-Path $path) { return [System.Reflection.Assembly]::ReflectionOnlyLoadFrom($path) }
    return $null
}
[System.AppDomain]::CurrentDomain.add_ReflectionOnlyAssemblyResolve($onResolve)

# Загружаем все сборки папки Managed — чтобы разруливались базовые типы (Boo/UnityScript)
Get-ChildItem $dir -Filter *.dll | ForEach-Object {
    try { [System.Reflection.Assembly]::ReflectionOnlyLoadFrom($_.FullName) | Out-Null } catch {}
}

$ac = [System.Reflection.Assembly]::ReflectionOnlyLoadFrom((Join-Path $dir 'Assembly-CSharp.dll'))
$failed = 0
try { $types = $ac.GetTypes() } catch [System.Reflection.ReflectionTypeLoadException] {
    $failed = $_.Exception.LoaderExceptions.Count
    $types = $_.Exception.Types | Where-Object { $_ -ne $null }
}
"TOTAL: $($types.Count), FAILED: $failed"
$types | Sort-Object FullName | ForEach-Object { $_.FullName } | Out-File -Encoding utf8 "E:\MysumerMulti\tools\all-types.txt"
