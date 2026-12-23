# gAPI Templates
Install the solution template: `dotnet new install gAPI.Templates@0.1.1-beta`.
Run `dotnet new gapi -n MyApp --help` for the template options. In Visual Studio search for gAPI solution in Create a new project.
This template scaffolds the API, optional MAUI/WASM frontends, independent service bus and realtime backplane choices, storage, shared contracts, optional Fabric host and Aspire development host, and local/integration tests.
Run .\gAPI.Templates\Test-Template.ps1 for the standard generated solutions; add -Matrix to build the full 50 protocol/provider combinations sequentially. The script removes its temporary outputs.
