# gAPI.Storage.Server

An Entity Framework Core-backed binary file storage server. Metadata, download tokens and file chunks are stored in the configured database. The hosting application selects its EF Core provider and manages database schema migrations.

Register the server with an EF Core provider, for example PostgreSQL:

    builder.Services.AddStorageServer(builder.Configuration, options =>
        options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

After building the host, call app.MapStorageServer(). Configure BaseUrl for download links. Use a dedicated database and create the schema before serving requests. The example uses SQLite in a local storage.db file.

Uploads, appends and deletes use database transactions and stream content in chunks. The prior EntityFrameworkDisk-based backend is not migrated automatically; back up legacy runtime files if they contain data you need.
