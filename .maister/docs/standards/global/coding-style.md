## Coding Style

### Automatic Formatting
Use automated tools to enforce consistent indentation, spacing, and line breaks. The frontend is formatted by oxfmt (`frontend/.oxfmtrc.jsonc`): the lefthook pre-commit hook formats staged files, and `pnpm format:check` is part of the frontend checks, so unformatted code fails before review rather than piling up. The backend has no formatter yet; it follows the style of the code around it and compiles warning-free (`TreatWarningsAsErrors`).

### Names From the Domain
Name things after the domain terms in `GLOSSARY.md` and the way the surrounding code already names them, without cryptic abbreviations.

### No Dead Code
Remove unused imports, commented-out blocks, and orphaned functions instead of leaving them behind.

### No Backward Compatibility Unless Required
Avoid extra code paths for backward compatibility unless explicitly needed.

### DRY (Don't Repeat Yourself)
Extract logic that is repeated and must change together; a single caller is no reason for an abstraction ([minimal-implementation.md](minimal-implementation.md)).

### Text Rules the Contract Fixes Go Through `JavaText`
A blank check, a strip and a length limit on text that reaches the API (`Platform/JavaText.cs`) count as the contract defines them, not as `string.Trim()`, `string.IsNullOrWhiteSpace` and `string.Length` do: blank and strip use Java's whitespace set (the no-break spaces U+00A0, U+2007 and U+202F are not whitespace), and a length counts code points, so a surrogate pair is one. A `.Length` check would accept or refuse a different set of values than the committed contract says.
