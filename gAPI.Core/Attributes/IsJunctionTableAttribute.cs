namespace gAPI.Core.Attributes;

[AttributeUsage(AttributeTargets.Interface | AttributeTargets.Class)]
public class IsJunctionTableAttribute : Attribute
{
    // On entities: opt into a junction selector. The foreign-key pair must be unique in the database.
    public IsJunctionTableAttribute() { UseSelector = true; }

    // Generated DTOs include the two target DTO types.
    public IsJunctionTableAttribute(Type typeLeft, Type typeRight) : this(typeLeft, typeRight, false) { }

    public IsJunctionTableAttribute(Type typeLeft, Type typeRight, bool useSelector)
    {
        TypeLeft = typeLeft;
        TypeRight = typeRight;
        UseSelector = useSelector;
    }

    public Type? TypeLeft { get; }
    public Type? TypeRight { get; }
    public bool UseSelector { get; }
}