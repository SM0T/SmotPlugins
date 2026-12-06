$old = 'SamplePlugin'; $new = 'SmotPlugins'
$skip = '\\(\.git|\.vs|bin|obj)(\\|$)'
$textExt = '.cs','.csproj','.sln','.json','.md','.yml','.yaml','.props','.targets','.xml','.txt','.editorconfig'

# Pass 1: replace text INSIDE files (text types only, so images can't get corrupted)
Get-ChildItem -Recurse -File -Force | Where-Object {
    $_.FullName -notmatch $skip -and $textExt -contains $_.Extension
} | ForEach-Object {
    # GetString keeps a BOM as a character; writing without a BOM re-encodes it,
    # so each file keeps whatever BOM state it had.
    $text = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($_.FullName))
    if ($text.Contains($old)) {
        [IO.File]::WriteAllText($_.FullName, $text.Replace($old, $new), [Text.UTF8Encoding]::new($false))
    }
}

# Pass 2: rename files/folders, DEEPEST first so renaming a parent can't break a child's path
Get-ChildItem -Recurse -Force | Where-Object {
    $_.FullName -notmatch $skip -and $_.Name.Contains($old)
} | Sort-Object { $_.FullName.Length } -Descending | ForEach-Object {
    Rename-Item -LiteralPath $_.FullName -NewName $_.Name.Replace($old, $new)
}