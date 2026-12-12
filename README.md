# Tally

A local-first Windows personal finance and investment portfolio desktop application built with C#, .NET 10, and Avalonia UI 11. Data is stored locally in SQLite and can optionally sync to Google Drive.

---

![Dashboard](images/dashboard.png)

![Portfolio](images/portfolio.png)

---

## DISCLAIMER

**This project is for my personal use. I will not distribute binaries, offer support, or respond to bug reports or feature requests.**

This is basically my finance spreadsheet rewritten in C#. I will modify it to suit my own needs without consideration for anyone else's workflow or environment. There will be no instructions or documentation. I may make breaking changes at any point.

If you want to use this software, you should fork the repository, build it yourself, and adjust it for your own needs.

---

## Development Prerequisites

- **.NET 10 SDK** — install via `winget`:
  ```powershell
  winget install Microsoft.DotNet.SDK.10
  ```
  or download from [dotnet.microsoft.com](https://dotnet.microsoft.com/download/dotnet/10.0).

No Visual Studio or C++ Build Tools are required.

## Development

Restore dependencies and build the solution:

```powershell
dotnet build
```

Run the desktop application:

```powershell
dotnet run --project src/Tally.App
```

Run the test suite:

```powershell
dotnet test
```

## Build

Package a self-contained single-file executable:

```powershell
.\publish.ps1
```

The executable will be output to `publish/Tally.exe`.
