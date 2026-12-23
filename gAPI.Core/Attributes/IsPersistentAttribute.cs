namespace gAPI.Core.Attributes;

/// <summary>Completes the caller's Task after durable broker acceptance, not after execution.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class IsPersistentAttribute : Attribute;