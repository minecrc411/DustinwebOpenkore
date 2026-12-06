# DustinWeb OpenKore

## Requirements

- Windows 10 or later
- .NET 9 SDK

Clone the repository with its OpenKore submodule:

```powershell
git clone --recurse-submodules https://github.com/minecrc411/DustinwebOpenkore.git
cd DustinwebOpenkore
```

If you already cloned it without submodules, run:

```powershell
git submodule update --init --recursive
```

## Build RagBot

From the repository root:

```powershell
dotnet restore .\RagBot.csproj
dotnet build .\RagBot.csproj --configuration Release
```

The output is written to `bin\Release\net9.0-windows\`.

## Run RagBot

Run with an optional process-name filter:

```powershell
dotnet run --project .\RagBot.csproj -- dustin
```

Omit `dustin` to show the process picker without a filter. RagBot creates
`config.json` in the current working directory when it saves its settings.

`RagBot.csproj` builds the RagBot application. `DustinWeb.cs`,
`DustinBridge.cs`, and `KoreSettings.cs` are separate utilities and do not yet
have project files in this repository.
