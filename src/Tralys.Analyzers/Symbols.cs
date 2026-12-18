using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Tralys.Analyzers;

static class Symbols
{
    public static bool IsTralysAnalyzersType(ITypeSymbol type, string name) =>
        type
            is {
                Name: var actual,
                ContainingType: null,
                ContainingNamespace:
                {
                    Name: "Analyzers",
                    ContainingNamespace:
                    { Name: "Tralys", ContainingNamespace.IsGlobalNamespace: true },
                },
            }
        && actual == name;

    public static bool IsDefinition(this ITypeSymbol type, string metadataName)
    {
        var definition = type.OriginalDefinition;
        var name = definition.ContainingNamespace is { IsGlobalNamespace: false } ns
            ? ns.ToDisplayString() + "." + definition.MetadataName
            : definition.MetadataName;
        return definition.ContainingType is null && name == metadataName;
    }

    public static bool DerivesFrom(this ITypeSymbol type, INamedTypeSymbol ancestor)
    {
        for (var at = type as INamedTypeSymbol; at is not null; at = at.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(at.OriginalDefinition, ancestor))
                return true;
        }
        return false;
    }

    public static IMethodSymbol Definition(IMethodSymbol method)
    {
        method = (method.ReducedFrom ?? method).OriginalDefinition;
        return method.PartialImplementationPart ?? method;
    }

    // An extension member's static implementation shares its declaration; its name alone matches overloads too.
    public static IMethodSymbol Implemented(IMethodSymbol method)
    {
        method = Definition(method);
        if (
            method.ContainingType is not { TypeKind: TypeKind.Extension, ContainingType: { } owner }
            || method.Locations.FirstOrDefault() is not { IsInSource: true } at
        )
            return method;
        foreach (var member in owner.GetMembers(method.Name))
        {
            if (member is IMethodSymbol implementation && implementation.Locations.Contains(at))
                return implementation;
        }
        return method;
    }

    public static IArgumentOperation? ArgumentOf(IAnonymousFunctionOperation lambda)
    {
        if (lambda.Parent is not IDelegateCreationOperation creation)
            return null;
        IOperation value = creation;
        var use = creation.Parent;
        while (
            use is IConversionOperation or ICoalesceOperation or ISwitchExpressionArmOperation
            || use is IConditionalOperation conditional && conditional.Condition != value
            || use is ISwitchExpressionOperation choice && choice.Value != value
        )
        {
            value = use;
            use = use.Parent;
        }
        return use as IArgumentOperation;
    }

    static readonly SymbolDisplayFormat PathFormat = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        memberOptions: SymbolDisplayMemberOptions.IncludeContainingType
    );

    public static string Name(ISymbol symbol) =>
        symbol switch
        {
            IMethodSymbol { MethodKind: MethodKind.AnonymousFunction } lambda => "a lambda in "
                + Name(lambda.ContainingSymbol),
            IMethodSymbol { MethodKind: MethodKind.LocalFunction } local => Name(
                local.ContainingSymbol
            )
                + "."
                + local.Name,
            IMethodSymbol { MethodKind: MethodKind.Constructor } constructor => "new "
                + constructor.ContainingType.ToDisplayString(PathFormat),
            _ => symbol.ToDisplayString(PathFormat),
        };

    public static int Order(ISymbol a, ISymbol b)
    {
        var x = a.Locations.FirstOrDefault();
        var y = b.Locations.FirstOrDefault();
        var byFile = string.CompareOrdinal(x?.SourceTree?.FilePath, y?.SourceTree?.FilePath);
        if (byFile != 0)
            return byFile;
        var bySpan = (x?.SourceSpan.Start ?? 0).CompareTo(y?.SourceSpan.Start ?? 0);
        return bySpan != 0
            ? bySpan
            : string.CompareOrdinal(a.ToDisplayString(), b.ToDisplayString());
    }
}
