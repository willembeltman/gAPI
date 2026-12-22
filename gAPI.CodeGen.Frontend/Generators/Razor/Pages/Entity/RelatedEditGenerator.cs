using gAPI.AutoComponent.Interfaces;
using gAPI.CodeGen.Frontend.Enums;
using gAPI.CodeGen.Frontend.Helpers;
using gAPI.CodeGen.Frontend.Models.Configs;
using gAPI.CodeGen.Frontend.Models.CrudModels;
using gAPI.CodeGen.Frontend.Models.ServiceModels;
using System.Text;
using System.Reflection;
using gAPI.Core.Attributes;

namespace gAPI.CodeGen.Frontend.Generators.Razor.Pages.Entity;

internal sealed class RelatedEditGenerator
{
    private readonly StringBuilder MarkupCode = new();
    private readonly StringBuilder FieldCode = new();
    private readonly StringBuilder LoadCode = new();
    private readonly StringBuilder DisposeCode = new();
    private readonly List<Interface> Services = [];

    public RelatedEditGenerator(CrudType owner, FrontendConfig config, ISharedReference listDataSource, ImportsGenerator imports)
    {
        foreach (var listBy in owner.ForeignListByMethods)
        {
            var relation = listBy.InterfaceMethod.MethodInfo.GetCustomAttribute<IsListByAttribute>();
            if (relation?.RelatedHidden == true || listBy.InterfaceMethod.IsHidden)
                continue;

            var child = listBy.ResponseType;
            var foreign = child?.Properties.FirstOrDefault(p => p.Name == listBy.ForeignKeyName);
            if (child == null || child.IsHidden || listBy.Interface.IsHidden || foreign == null ||
                (!foreign.DtoProperty.PropertyInfo.CanWrite && relation?.RelatedReadOnly != true) || foreign.IsStateManaged ||
                !child.Properties.Any(p => p.IsKey))
                continue;

            var foreignType = foreign.DtoProperty.PropertyInfo.PropertyType;
            if ((Nullable.GetUnderlyingType(foreignType) ?? foreignType) != owner.KeyProperty.DtoProperty.PropertyInfo.PropertyType)
                continue;

            imports.Reg(child);
            var prefix = "Related" + child.Name + "By" + foreign.Name;
            var title = RelationTitle(listBy, child.Name.ToMultiple() + " (" + foreign.Name + ")");
            if (relation?.RelatedReadOnly == true || foreign.IsReadOnly)
            {
                var tableName = (config.UseAutoComponents ? "Auto" : "") + child.Name + "TableList";
                var hideColumns = foreign.ForeignKeyNameProperty is { } foreignName
                    ? $"{foreign.Name},{foreignName.Name}"
                    : foreign.Name;
                MarkupCode.AppendLine($$"""
                @if ({{prefix}} != null)
                {
                    <section class="mt-4">
                        <h4>{{title}}</h4>
                        <div style="max-height:400px; overflow:auto;">
                            <{{tableName}} DataSource="{{prefix}}" HideColumns="{{hideColumns}}" />
                        </div>
                    </section>
                }
                """);
                MarkupCode.AppendLine();
                AddSource(prefix, child, listDataSource, listBy,
                    "parentKey, skip, take, orderBy, ct", "null", false, tableForeignKey: foreign.Name);
                continue;
            }

            var other = child.Properties.Where(p => p.Name != foreign.Name && p.ListByMethod != null && p.ForeignKeyType != null).ToArray();
            var hasPayload = child.Properties.Any(p => !p.IsKey && !p.IsForeignName && !p.IsReadOnly && !p.IsStateManaged && p.ListByMethod == null);
            if (child.Dto.UseJunctionSelector && other.Length == 1 && !hasPayload &&
                child.CreateMethod != null && child.DeleteMethod != null && IsJunctionEnd(owner, child, other[0]))
            {
                AddJunction(owner, child, foreign, other[0], listBy, imports);
                continue;
            }

            var dropdowns = child.Properties.Where(p => !p.IsKey && !p.IsForeignName && !p.IsStateManaged && !p.IsImmutable &&
                !p.IsReadOnly && p.Name != foreign.Name && p.ForeignKeyType != null && p.ListMethod != null).ToArray();
            var gridName = (config.UseAutoComponents ? "Auto" : "") + child.Name + "GridEdit";
            var dropdownMarkup = string.Concat(dropdowns.Select(p => $"\n            {p.Name.ToMultiple()}=\"{prefix}{p.Name.ToMultiple()}\""));
            MarkupCode.AppendLine($$"""
            @if ({{prefix}} != null)
            {
                <section class="mt-4">
                    <h4>{{title}}</h4>
                    <{{gridName}}
                        DataSource="{{prefix}}"
                        HideColumns="{{foreign.Name}}"{{dropdownMarkup}} />
                </section>
            }
            """);
            MarkupCode.AppendLine();
            AddSource(prefix, child, listDataSource, listBy,
                $"parentKey, skip, take, orderBy, ct", $"row => row.{foreign.Name} = parentKey", true);
            foreach (var property in dropdowns)
            {
                var target = property.ForeignKeyType!;
                imports.Reg(target);
                AddSource(prefix + property.Name.ToMultiple(), target, listDataSource,
                    property.ListMethod!, "skip, take, orderBy, ct", "null", false, isDropdown: true);
            }
        }
    }

    private static string RelationTitle(CrudMethod method, string fallback)
    {
        var title = method.InterfaceMethod.MethodInfo.GetCustomAttribute<TitleAttribute>()?.Name;
        return System.Net.WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(title) ? fallback : title).Replace("@", "&#64;");
    }

    private static bool IsJunctionEnd(CrudType owner, CrudType child, CrudProperty other)
    {
        var target = other.ForeignKeyType!;
        if (target.ListMethod == null || other.IsStateManaged || other.IsReadOnly || !other.DtoProperty.PropertyInfo.CanWrite ||
            other.DtoProperty.PropertyInfo.PropertyType != target.KeyProperty.DtoProperty.PropertyInfo.PropertyType)
            return false;
        var left = child.Dto.JunctionLeftRealType?.Type;
        var right = child.Dto.JunctionRightRealType?.Type;
        return (left == owner.ResponseType && right == target.ResponseType) ||
            (right == owner.ResponseType && left == target.ResponseType);
    }

    private void AddJunction(CrudType owner, CrudType child, CrudProperty foreign, CrudProperty other, CrudMethod listBy, ImportsGenerator imports)
    {
        var target = other.ForeignKeyType!;
        imports.Reg(target);
        imports.Reg("gAPI.Core.Client.Razor");
        var list = Method(listBy);
        var targetList = Method(target.ListMethod);
        var create = Method(child.CreateMethod);
        var delete = Method(child.DeleteMethod);
        var label = other.ForeignKeyNameProperty is { } name ? $"link.{name.Name} ?? link.{other.Name}.ToString()" : $"link.{other.Name}.ToString()";
        MarkupCode.AppendLine($$"""
            @if ({{owner.Name}}?.Model is { } junctionParent{{child.Name}}{{foreign.Name}})
            {
                <section class="mt-4">
                    <h4>{{RelationTitle(listBy, target.Name.ToMultiple())}}</h4>
                    <JunctionPicker TLink="{{child.Name}}" TTarget="{{target.Name}}" TTargetKey="{{target.KeyProperty.TypeSimpleName}}"
                        @key="junctionParent{{child.Name}}{{foreign.Name}}.{{owner.KeyProperty.Name}}"
                        ListLinked="(skip, take, orderBy, ct) => {{list}}(junctionParent{{child.Name}}{{foreign.Name}}.{{owner.KeyProperty.Name}}, skip, take, orderBy, ct)"
                        ListTargets="{{targetList}}"
                        LinkTargetKey="link => link.{{other.Name}}"
                        TargetKey="target => target.{{target.KeyProperty.Name}}"
                        LinkLabel="link => {{label}}"
                        TargetLabel="target => target.ToString()"
                        CreateLink="(key, ct) => {{create}}(new {{child.Name}} { {{foreign.Name}} = junctionParent{{child.Name}}{{foreign.Name}}.{{owner.KeyProperty.Name}}, {{other.Name}} = key }, ct)"
                        DeleteLink="(link, ct) => {{delete}}(link.{{child.KeyProperty.Name}}, ct)" />
                </section>
            }
            """);
        MarkupCode.AppendLine();
    }

    private void AddSource(string variable, CrudType type, ISharedReference listDataSource, CrudMethod list, string listArgs, string setForeignKey, bool editable, bool isDropdown = false, string? tableForeignKey = null)
    {
        var dataType = $"{listDataSource.Name}<{type.Name}, {type.KeyProperty.TypeSimpleName}>";
        FieldCode.AppendLine($"private {dataType}? {variable};");
        LoadCode.AppendLine($"""
            {variable} = new {dataType}(
                JS,
                StateHasChanged,
                GetPrimaryKey: row => row.{type.KeyProperty.Name},
                List: (skip, take, orderBy, ct) => {Method(list)}({listArgs}),
                SetForeignKey: {setForeignKey},
                Create: {(editable ? Method(type.CreateMethod) : "null")},
                Read: {(editable ? Method(type.ReadMethod) : "null")},
                Update: {(editable ? Method(type.UpdateMethod) : "null")},
                Delete: {(editable ? Method(type.DeleteMethod) : "null")},
                FileUpdate: {(editable ? Method(type.Methods.FirstOrDefault(m => m.InterfaceMethod.IsFileUpdate)) : "null")},
                FileDelete: {(editable ? Method(type.Methods.FirstOrDefault(m => m.InterfaceMethod.IsFileDelete)) : "null")}{(isDropdown ? DropDownNavigation.SourceArgument(type, 4) : tableForeignKey != null ? DropDownNavigation.TableSourceArgument(type, tableForeignKey, 4) : "")});
            loadTasks.Add({variable}.InitialiseAsync());
            """);
        LoadCode.AppendLine();
        DisposeCode.AppendLine($$"""
        if ({{variable}} != null)
        {
            await {{variable}}.DisposeAsync();
            {{variable}} = null;
        }
        """);
    }

    private string Method(CrudMethod? method)
    {
        if (method == null)
            return "null";
        Services.Add(method.Interface);
        return $"{method.Interface.Name.ToCamelCase()}.{method.Name}";
    }

    public IEnumerable<Interface> Interfaces => Services.DistinctBy(s => s.FullName);
    private static string Indent(StringBuilder code, int spaces)
    {
        if (code.Length == 0)
            return string.Empty;
        var indent = new string(' ', spaces);
        return string.Join(Environment.NewLine, code.ToString().TrimEnd().Replace("\r\n", "\n").Split('\n')
            .Select(line => string.IsNullOrWhiteSpace(line) ? string.Empty : indent + line.TrimEnd()));
    }

    public string Markup => MarkupCode.Length == 0 ? string.Empty : Environment.NewLine + Environment.NewLine + Indent(MarkupCode, 12);
    public string Fields => Indent(FieldCode, 4);
    public string Load => Indent(LoadCode, 12);
    public string Dispose => Indent(DisposeCode, 8);
}
