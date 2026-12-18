# Chuva de Bala opening checks

The opening check starts with the boot package and the two prologue map candidates. Some files with a package extension have an unrecognized signature. The report keeps those files visible as unresolved inputs.

## Build and run the synthetic tests

Use the .NET 9 SDK and a sibling checkout of [Demake Harness](https://github.com/Engrenagens-do-Passado/demake-harness). Run the commands from the game project's root in PowerShell. Set `$work` to a fresh private directory outside both repositories. In Sweet Storage environments, use the absolute path returned by your lease. The tests do not need a game installation.

~~~powershell
$project = (Get-Location).Path
$env:TEMP = $env:TMP = $env:TMPDIR = $work
$env:DOTNET_PROCESSOR_COUNT = '1'
dotnet build "tools/OpeningScan/OpeningScan.csproj" -c Release -m:1 --disable-build-servers --artifacts-path "$work/sdk"
$tool = "$work/sdk/bin/OpeningScan/release/OpeningScan.dll"
dotnet $tool --self-test
~~~

For a different checkout layout, add `"-p:Ue3HarnessRoot=$harnessRoot"` to the build and use that checkout's CLI project below. The project references the shared C# library in `helengine.demake.unreal3`.

## Check a local installation

~~~powershell
dotnet build ../demake-harness/src/Ue3Harness/Ue3Harness.csproj -c Release -m:1 --disable-build-servers --artifacts-path "$work/shared"
$harness = "$work/shared/bin/Ue3Harness/release/ue3-harness.dll"
dotnet $harness steam --app 501590
~~~

Set `$installation` to the absolute installation directory from the manifest. Check that the download is complete. Use a new output path for every run. A table scan with exit code 2 has gaps. Review the inventory before running the game-specific checks.

~~~powershell
dotnet $harness acervo --modo tabelas --raiz $project --alvos "$project/settings/source.json" --destino "$work/tables"
$inventory = "$work/tables/bulletstorm.files.jsonl"
Copy-Item -LiteralPath "$project/tools/OpeningScan/example.json" -Destination "$work/opening-config.json"
# Edit the three path fields in this private copy before continuing.
dotnet $tool "$work/opening-config.json"
dotnet $tool --summary "$work/opening-report.json"
~~~

## Reading the results

In the private configuration, set `Inventory` to the absolute path in `$inventory`, `Root` to the installation directory, and `Output` to a new file named `opening-report.json` inside your work directory. Use escaped backslashes or forward slashes in JSON. Set `PackagePatterns` to an empty array for an inventory-only inspection.

The boot map is declared with a `.storm` name. Cooked maps can use `.upk`, so a file extension alone cannot identify them. The example selects the boot package, two prologue candidates and two cutscene candidates. The report retains unknown signatures, size and prefix checks, relevant exports, direct imports and possible matches. Recognized selected files receive full source and expanded hashes. The per-file read budget and the shared expansion limits both apply.

An unknown signature prevents decoding. A size and prefix check cannot verify the full contents. A matching name in a name table is only a clue. A missing import match leaves dynamic dependencies unresolved. No guessed decoder or decryption is attempted.

Exit code 0 requires complete selected coverage and no unknown signatures, 2 indicates partial coverage including empty selections, and 1 indicates invalid input or report failure. The synthetic checks cover wildcards, class selection, safe paths and ancestry, format rejection, changed files and truncation.

Keep personal reports, game files, inputs, recordings and build artifacts out of Git.

For an unknown signature, [compare the file header with configured movie names](PREFIX-REVIEW.md). The report keeps candidate names and format evidence separate.
