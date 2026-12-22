<img src="../gAPI_logo.png" alt="gAPI by Willem-Jan Beltman - Logo" width="300">

# gAPI.CodeGen.Frontend

## Generate your entire Blazor frontend from your backend.

gAPI.CodeGen.Frontend is the primary frontend generator of the gAPI platform.
It transforms your backend Service Model into a complete, fully wired Blazor application — automatically.

- No scaffolding.
- No duplicated DTOs.
- No broken contracts.
- Your backend becomes the single source of truth.

## What does it generate?

From your backend service model ([GenerateApi] services and generated CRUD services), this package generates:

- Blazor WebAssembly Project
- Pages
- Components
- Navigation
- Client bindings
- API clients
- Blazor MAUI Project
- Native Blazor MAUI UI layer
- Mobile-ready layouts
- Shared client infrastructure
- Shared Razor Project
- Layouts
- Components
- Imports
- Base UI architecture
- Navigation structure
- Everything is wired automatically.

## How it works

gAPI.CodeGen.Frontend is a reflection-based and Roslyn analyzer powered generator.

You reference this package in your solution, then invoke the generator with:

Assembly references to your backend

Generator configuration (output paths, project layout, naming rules, etc.)

The generator scans your Service Model and produces ready-to-run Blazor projects.

Your backend defines:

- Which services exist
- Which CRUD endpoints exist
- Which DTOs exist
- Which UI pages and components must exist

The frontend is built directly from that blueprint.

## Why this exists

Because manually wiring frontends to APIs is:

- Slow
- Error-prone
- Repetitive
- And never stays in sync

gAPI flips the model:

Your backend is your UI contract.

Change your backend → regenerate → your UI updates automatically.

## Perfect for

- Rapid application prototyping
- Microservice-based systems
- Internal tools
- Serverless and small Azure App Service deployments
- Teams that want to move fast without frontend boilerplate hell

Status

Version 0.0.4-beta
Active development – core generation pipelines are in place.
## Related records on edit pages

The frontend generator adds a GridEdit below an existing record's edit form when a related CRUD contract exposes `[IsListBy]`. The parent foreign key is fixed by the data source and the related rows are saved independently. Details remain read-only.

For a pure join entity, opt into a two-list selector by putting `[IsJunctionTable]` on the **entity**. Ensure that the database enforces a unique index or key on the pair of foreign keys. The backend generator forwards the target DTO types and selector flag; the frontend generator uses that flag to show available and linked items. Link/unlink operations create or delete only the join row. A join with editable payload fields, or an older automatically marked DTO without the explicit selector flag, continues to use GridEdit. Regenerate the backend DTOs and then the frontend pages after changing entity attributes.
