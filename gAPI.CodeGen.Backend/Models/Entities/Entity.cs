using gAPI.CodeGen.Backend.Helpers;
using gAPI.Core.Attributes;
using System.Reflection;

namespace gAPI.CodeGen.Backend.Models.Entities;

public class Entity : SharedReference
{
    public Entity(DbSet dbSet, Type type)
    {
        DbSet = dbSet;
        Type = type;
        Name = type.Name;
        Namespace = type.Namespace;

        HasIStorageFileInterface = ReflectionHelper.HasIStorageFileInterface(Type);
        HasIReadonlyStorageFileInterface = ReflectionHelper.HasIReadonlyStorageFileInterface(Type);

        IsHidden = type
            .GetCustomAttribute<IsHiddenAttribute>() != null;

        HasLinkAttributes = type
            .GetCustomAttributes<HasLinkAttribute>();

        Properties = type
            .GetProperties()
            .Where(p => p.CanRead)
            .Select(p => new EntityProperty(this, p))
            .ToArray();

        IsAuthorize = type
            .GetCustomAttribute<IsAuthorizedAttribute>() != null;

        IsUser = type
            .GetCustomAttribute<IsUserAttribute>() != null;

        IsEntryPoint = type
            .GetCustomAttribute<IsEntryPointAttribute>() != null;
    }

    public DbSet DbSet { get; }
    public Type Type { get; }
    public bool HasIStorageFileInterface { get; }
    public bool HasIReadonlyStorageFileInterface { get; }
    public bool IsHidden { get; }
    public IEnumerable<HasLinkAttribute> HasLinkAttributes { get; }
    public bool IsUser { get; }
    public bool IsEntryPoint { get; }
    public bool IsAuthorize { get; }
    public EntityProperty[] Properties { get; }

    public string? Title => Type.GetCustomAttribute<TitleAttribute>()?.Name;
    public bool IsNavigationHidden => Type.GetCustomAttribute<IsNavigationHiddenAttribute>() != null;
    public bool IsPageHidden => Type.GetCustomAttribute<IsPageHiddenAttribute>() != null;
    public bool IsJunctionTable => Type.GetCustomAttribute<IsJunctionTableAttribute>() != null;

    //EntityProperty[]? _StateProperties;
    //public EntityProperty[] StateProperties
    //    => _StateProperties ??= Properties
    //        .Where(a => a.ForeignKey != null)
    //        .ToArray();

    EntityProperty? _PrimaryKeyProperty;
    public EntityProperty KeyProperty
        => _PrimaryKeyProperty ??= Properties
            .First(a => a.IsKey);

    EntityProperty[]? _ForeignKeyProperties;
    public EntityProperty[] ForeignKeyProperties
        => _ForeignKeyProperties ??= Properties
            .Where(a => a.IsHidden == false && a.IsNavigationItem)
            .ToArray();

    EntityProperty[]? _ForeignListProperties;
    public EntityProperty[] ForeignListProperties
        => _ForeignListProperties ??= Properties
            .Where(a => a.IsHidden == false && a.IsNavigationList)
            .ToArray();

    public override string ToString() => Name;
}