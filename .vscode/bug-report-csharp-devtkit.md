# Bug Report: C# Dev Kit Language Server crashes on non-standard URI schemes

## Summary

The Microsoft.CodeAnalysis.LanguageServer.exe crashes with an **unhandled `InvalidOperationException`** when it encounters documents with non-standard URI schemes (e.g., `_claude_vscode_fs_right:`). This triggers a crash-restart loop — after 5 crashes in 3 minutes, the server permanently stops.

---

## Environment

| Item | Version |
|------|---------|
| VS Code | 1.128.0 |
| C# Dev Kit | v2.140.9 (ms-dotnettools.csharp) |
| C# Dev Kit (Dev Kit) | v3.20.199 (ms-dotnettools.csdevkit) |
| .NET Runtime | 10.0.5 |
| OS | Windows 10 Pro 19045 x64 |
| Project type | WPF (.NET) |

---

## Steps to Reproduce

1. Open a WPF project in VS Code with C# Dev Kit installed
2. Use any tool/extension that opens a document with a non-standard URI scheme, e.g.:
   - `_claude_vscode_fs_right:/d:/path/to/MainWindow.xaml`
3. The C# language server receives the `textDocument/didOpen` notification with this URI
4. The server crashes

The issue is **not specific to Claude Code** — any extension that uses a custom virtual file system URI scheme will trigger this.

---

## Crash Stack Trace

```
[textDocument/didOpen] [LSP] Unable to parse URI _claude_vscode_fs_right:/d:/06_Source Code/…/MainWindow.xaml

System.InvalidOperationException: URI _claude_vscode_fs_right:/d:/…/MainWindow.xaml could not be parsed - file Extensions.cs line 64
   at Microsoft.CodeAnalysis.Contract.Fail(String message, Int32 lineNumber, String filePath)
   at Microsoft.CodeAnalysis.LanguageServer.Extensions.GetRequiredParsedUri(DocumentUri documentUri)
   at Microsoft.VisualStudio.DesignTools.CodeAnalysis.Handlers.Color.ColorHandler.GetTextDocumentUri(DocumentColorParams request)
   at Microsoft.CodeAnalysis.ExternalAccess.Xaml.XamlRequestHandlerBase`2.GetTextDocumentIdentifier(TRequest request)
   at Microsoft.CodeAnalysis.LanguageServer.Handler.RequestContextFactory.CreateRequestContextAsync[TRequestParam](…)
   at Microsoft.CommonLanguageServerProtocol.Framework.QueueItem`1.CreateRequestContextAsync[TRequest](…)
   at Microsoft.CommonLanguageServerProtocol.Framework.RequestExecutionQueue`1.ProcessQueueCoreAsync[TRequest,TResponse](…)
   …
```

Server exit code: `3762504530` (0xE0434352 = CLR unhandled exception)

---

## Analysis

The crash originates from:

1. **`Extensions.GetRequiredParsedUri()`** (Extensions.cs:64) — calls `Contract.Fail()` when the URI cannot be parsed, instead of throwing a catchable exception
2. **`ColorHandler.GetTextDocumentUri()`** — the XAML tools extension receives a `document/documentColor` request for a URI it doesn't understand
3. The **`Contract.Fail()`** call triggers a fail-fast (process-level crash), not a recoverable exception

The crash loop pattern:
```
Server start → receive didOpen with bad URI 
→ ColorHandler.GetTextDocumentUri() called 
→ GetRequiredParsedUri() → Contract.Fail() → unhandled exception 
→ Process crash → Auto-restart → repeat × 5 → permanently stopped
```

---

## Expected Behavior

When the language server receives a document URI with an unrecognized scheme:

1. **Log a warning** (e.g., "Skipping document with unsupported URI scheme: _claude_vscode_fs_right:…")
2. **Return gracefully** (e.g., return null or an empty result for that document)
3. **Do NOT crash** the entire language server process

The `GetRequiredParsedUri()` method should validate the URI and throw a recoverable exception (or return a result type) rather than calling `Contract.Fail()` for what is ultimately an external input validation issue.

---

## Additional Context

- 10 crash dump files were generated within 3 minutes (~151 MB)
- The crash is **XAML-specific**: it occurs in `ColorHandler` (XAML design tools). Pure C# files with the same URI scheme trigger warnings but don't crash
- This appears to affect **all** WPF/XAML projects when non-standard URIs are involved