$dir = "E:\My Summer Car\mysummercar_Data\Managed"
$onResolve = [System.ResolveEventHandler]{
    param($sender, $args)
    $name = ($args.Name -split ',')[0].Trim()
    $path = Join-Path $dir ($name + '.dll')
    if (Test-Path $path) { return [System.Reflection.Assembly]::ReflectionOnlyLoadFrom($path) }
    return $null
}
[System.AppDomain]::CurrentDomain.add_ReflectionOnlyAssemblyResolve($onResolve)

$ac = [System.Reflection.Assembly]::ReflectionOnlyLoadFrom((Join-Path $dir 'Assembly-CSharp.dll'))
try { $types = $ac.GetTypes() } catch [System.Reflection.ReflectionTypeLoadException] {
    $types = $_.Exception.Types | Where-Object { $_ -ne $null }
}

$types | Sort-Object FullName | ForEach-Object { $_.FullName } | Out-File -Encoding utf8 "E:\MysumerMulti\tools\all-types.txt"

# MonoBehaviour'ы игры (не PlayMaker/SWS/прочие библиотечные)
"=== Game MonoBehaviours (top-level namespace empty) ==="
$types | Where-Object {
    $_.BaseType -ne $null -and
    $_.BaseType.FullName -eq 'UnityEngine.MonoBehaviour' -and
    ($_.Namespace -eq $null -or $_.Namespace -eq '')
} | Sort-Object Name | ForEach-Object { $_.Name }
