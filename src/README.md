## Packages Upgrade

Requires the .NET 11 SDK. Applications and tests target `net11.0`, or
`net11.0-windows` for Windows desktop projects.

Package versions are managed in `src\Directory.Packages.props` and
`tests\Directory.Packages.props`. Keep EF Core packages, including the SQLite
test provider, on the same version.

List

`dotnet list "AF0E.slnx" package --outdated`

Upgrade
```
dotnet tool install --global dotnet-outdated-tool
dotnet outdated "AF0E.slnx" --upgrade
```

Verify
```
dotnet build "AF0E.slnx"
dotnet test "AF0E.slnx"
```

Logbook API integration tests share a `WebApplicationFactory<Program>` through
`WebApplicationCollection`. Add new API-hosted test classes to this nonparallel
collection to avoid competing initialization of the global Serilog bootstrap logger.
