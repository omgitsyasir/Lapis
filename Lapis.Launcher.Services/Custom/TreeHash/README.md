# lapis-tree-v1: deterministic tree hashes

A tree hash is one value, `tree:blake3:{64 lowercase hex}`, for every file in a folder. Two machines with the
same files get the same value on Windows and Linux, from the launcher (`TreeHashService`, .NET, `Blake3`
3.0.2, managed) and from LapisPacker (Go, `lukechampine.com/blake3`). The code that defines it is
`LapisTreeSpec.cs` and `TreeExclusions.cs`. The test vectors in
`Lapis.Launcher.Services.Tests/Custom/TreeHash/vectors/` pin it: `vectors.json` was computed from
`cases.json` by `reference-go/`, a separate Go implementation, and the .NET tests write each case to disk and must
match it. Change the format only as `lapis-tree-v2`, never in place.

## Walking

- **Paths.** Relative to the root, joined with `/`. Each name is NFC-normalised and otherwise kept as on
  disk, including case. A `\` inside a Linux file name stays part of that name.
- **Names that can't be hashed (errors).** Control characters (U+0000–U+001F, U+007F), U+FFFD (what .NET makes of
  bytes that aren't UTF-8), unpaired surrogates, `.` and `..`. Two names in one folder that are equal after NFC
  are also an error.
- **Warnings, recorded but not fatal.** Names that differ only in case, names Windows can't hold (a trailing
  dot or space, `<>:"|?*\`, or `CON`, `NUL`, `COM1`...), and links to absolute paths.
- **Links and junctions** are never followed. Each one is an entry hashed from its target string: `\` becomes `/`,
  then NFC, then UTF-8.
- **Hidden and system files** (dot-files on Linux) are included.
- **Not hashed:** empty folders, file modes and exec bits (Windows has none), timestamps, and NTFS alternate data
  streams (e.g. `Zone.Identifier`).
- **Changed or unreadable files.** A file that changes while it's read (size or mtime) is read once more, then
  fails the hash. An unreadable file or folder also fails it.

## Exclusions

Patterns are anchored at the root and split on `/`. ASCII letters match case-insensitively; other letters match
exactly.

- `*` matches any run of characters within a segment.
- `?` matches one code point.
- A `**` segment matches zero or more segments.
- A trailing `/` makes a pattern match folders only. Without it, a pattern matches files and folders. Links are
  leaves, so folder-only patterns never match them.
- An entry is excluded if it matches itself or any folder above it matches.

Normalising a pattern does the following: `\` becomes `/`, a leading `/` or `./` is dropped, repeated `/` collapse
to one, then NFC, then ASCII lowercase.

These are always excluded: `lapis_tree.json`, `.lapis-vanilla/`, `.lancommander/` (the launcher's manifest and
scripts), `.lapispacker/` and `lapis_manifest.json` (both regenerated with timestamps). Callers add save folders
and overlay files.

**The effective patterns are part of the hash.** Two sides that exclude different things get different roots,
even when no file matches the difference.

## The root

```
lapis-tree-v1\n
x\t{pattern}\n                    each effective pattern, distinct, sorted
f\t{size}\t{blake3 hex}\t{path}\n    each file
l\t{size}\t{blake3 hex}\t{path}\n    each link (size and hash of its target)
```

- Patterns and entries are sorted by **UTF-8 bytes**. Go's string order already is; in .NET use
  `LapisTreeSpec.Utf8Order`, never `string.CompareOrdinal`, which puts U+1F600 before U+E000.
- The root is `tree:blake3:` followed by the BLAKE3 hex of those bytes.

## `lapis_tree.json`

The file is written at the root and records the effective `exclude` list and every entry. Each entry has its
`path`, `size` and `blake3`, plus fields that aren't hashed: `modified`, `link` and `fingerprint`.

Fingerprints cover `*.exe` and the Steam API libraries: PE/ELF machine, PE subsystem and timestamp, SteamStub
`.bind` section. They're kept outside the root so these rules can change without changing any hash.

The root is always recomputed from the entries, never from the file's bytes, because JSON encoders differ.
`ReuseUnchanged` trusts a previous file's hash for a file with the same size and mtime. `VerifyAsync` never does.
