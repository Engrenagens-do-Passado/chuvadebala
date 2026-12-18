# Bounded unknown-file review

`--prefix-review <configuration.json>` observes at most 128 bytes at offset zero of each expected inventory file whose version is null. It checks current file length and the original inventory prefix hash, preserving the inventory SHA-256 and current sample hash/hex. It never transforms bytes, scans payloads, decrypts, decompresses, plays media or invokes any codec. It does not grant package-reader support.

The tested header families are Unreal package magic (both byte orders), RIFF, Ogg version zero, and documented Bink 1/2 revisions. Bink candidates require positive frame/dimension/rate scalars, bounded dimensions and matching declared file size. RIFF candidates require matching container length. These are header candidates. They cannot confirm whether the contents are valid or decodable. A negative result means none of the tested direct headers was found. It does not rule out another container, an outer wrapper or raw bulk data. There is no universal raw-bulk signature. Empty and shorter-than-16-byte files are counted separately. A zero sample does not prove a placeholder and no such interpretation is made.

## Header references

- [FFmpeg Bink demuxer: probe and header scalar definitions](https://raw.githubusercontent.com/FFmpeg/FFmpeg/master/libavformat/bink.c). This source is consulted as documentation. This check does not invoke FFmpeg.
- [Microsoft RIFF structure and length semantics](https://learn.microsoft.com/en-us/windows/win32/xaudio2/resource-interchange-file-format--riff-).
- [Xiph RFC 3533: Ogg page capture pattern and stream version](https://www.xiph.org/ogg/doc/rfc3533.txt).
- Unreal magic follows the existing Demake Harness package reader; no alternative interpretation is introduced.

## Private settings

```json
{
  "Inventory": "C:\\private\\inventory\\bulletstorm.files.jsonl",
  "Root": "D:\\authorized-installation",
  "Output": "C:\\private\\prefix-review.json",
  "ConfigFiles": ["StormGame/Config/DefaultEngine.ini"],
  "DeclarationKeys": ["StartupMovies", "SkippableMovies", "AlwaysLoadedMovies", "Language", "PortugueseLanguageExt"]
}
```

Configuration files are read as INI declarations, with source SHA-256, section, line, operator, key and value retained. Operators and configuration inheritance are **not evaluated**. Exact case-insensitive equality of a declared movie value and an unknown file basename is reported separately as a configuration association. No suffix convention is inferred and association does not identify the binary format or prove a runtime dependency. Language declarations do not prove the active session language.

Follow the [opening setup](DIAGNOSTICS.md) to obtain a private work directory, the installation path and the inventory. Save the adjusted settings above in `$work/prefix-settings.json`. Run from the repository root with the sibling Demake Harness checkout.

```powershell
$project = (Get-Location).Path
$env:TEMP = $env:TMP = $env:TMPDIR = $work
$env:DOTNET_PROCESSOR_COUNT = '1'
dotnet build "$project\tools\OpeningScan\OpeningScan.csproj" -c Release -m:1 --disable-build-servers --artifacts-path "$work\prefix-sdk" -p:UseSharedCompilation=false
$tool = "$work\prefix-sdk\bin\OpeningScan\release\OpeningScan.dll"
dotnet $tool --self-test
dotnet $tool --prefix-self-test
dotnet $tool --prefix-review "$work\prefix-settings.json"
```

The 14 synthetic prefix/configuration checks cover empty/short/unknown bytes, zero samples, valid and inconsistent RIFF lengths, valid/truncated/invalid-rate Bink headers, Ogg versions and preserved INI remove operators, sections, comments and line numbers. Original package metadata tests remain available through `--self-test`.

Reports must be new and remain private. Review returns 2 while unknown inventory entries remain. A movie declaration alone cannot identify the file format. It returns 3 for an empty selection and 1 for invalid invocation, configuration or report creation errors through the existing entry point.
