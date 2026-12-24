# gAPI Templates
Install the solution template: `dotnet new install gAPI.Templates@0.1.2-beta`.
Run `dotnet new gapi -n MyApp --help` for the template options. In Visual Studio search for gAPI solution in Create a new project.
This template scaffolds the API, optional MAUI/WASM frontends, independent service bus and realtime backplane choices, storage, shared contracts, optional Fabric host and Aspire development host, and local/integration tests. The generated solution includes a PostgreSQL-backed application data layer, User and WeatherStation entities, and separate backend and optional frontend CRUD generation projects. The development Aspire host provisions PostgreSQL; integration tests use an isolated in-memory database.
Run .\gAPI.Templates\Test-Template.ps1 for the standard generated solutions; add -Matrix to build the full 50 protocol/provider combinations sequentially. The script removes its temporary outputs.

Use `--deployment None|Docker|Kubernetes` to select no deployment files, Dockerfiles and an image build script, or those same Docker files plus plain Kubernetes manifests. The generated application README explains database configuration, CRUD generation and deployment.

Use `.\gAPI.Templates\Test-KubernetesTemplate.ps1 -Matrix` to render and validate all independent bus/backplane combinations using local Kustomize, without contacting any cluster.
