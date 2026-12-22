using gAPI.CodeGen.Backend.Models;

namespace gAPI.CodeGen.Backend.Generators.Shared.StateDtos;

public class StateGenerator : BaseGenerator
{
    public StateGenerator(
        BackendGenerator context,
        StateDtoGenerator user)
    {
        Directory = context.Config.Shared_StateDtosDirectory;
        Namespace = context.Config.Shared_StateDtosNamespace;

        Context = context;
        User = user;

        Name = context.Config.Shared_StateDtoName;
        FileName = $"{Name}.cs";
    }

    public BackendGenerator Context { get; }
    public DbContext DbContext => Context.DbContext;

    public StateDtoGenerator User { get; }
    //public StateDtoGenerator[] StateObjects { get; }
    public SharedReference IsStateDto => Context.SharedReferences.IsStateDto;

    public void GenerateCode()
    {
        Reg("gAPI.Core.Dtos");

        Code = $@"{GetNamespacesCode()}
namespace {Namespace};

public class {Name}
    : AuthStateDto
{{
}}";

        Save(false);
    }
}