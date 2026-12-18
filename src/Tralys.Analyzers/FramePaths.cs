using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Tralys.Analyzers;

static class FramePaths
{
    const string FramePath = "FramePathAttribute";

    const string ColdPath = "ColdPathAttribute";

    public static bool IsCold(ISymbol symbol) =>
        Carries(symbol, ColdPath)
        || symbol is IMethodSymbol { AssociatedSymbol: { } associated }
            && Carries(associated, ColdPath);

    public static bool OnFramePath(ISymbol symbol)
    {
        for (var s = symbol; s is not null and not INamespaceSymbol; s = s.ContainingSymbol)
        {
            if (IsCold(s))
                return false;
            if (
                MarkedOrInherited(s)
                || s is IMethodSymbol { AssociatedSymbol: { } associated }
                    && MarkedOrInherited(associated)
            )
                return true;
        }
        return false;
    }

    public static bool IsCarrier(IAnonymousFunctionOperation lambda) =>
        lambda.Parent is IDelegateCreationOperation creation && IsCarrier(creation);

    public static bool IsCarrier(IDelegateCreationOperation creation) =>
        creation.Type is INamedTypeSymbol type && Marked(type.OriginalDefinition)
        || Symbols.ArgumentOf(creation) is { Parameter: { } parameter } && Marked(parameter);

    public static bool IsRoot(IOperation operation) =>
        operation switch
        {
            IAnonymousFunctionOperation lambda => IsCarrier(lambda),
            ILocalFunctionOperation local => Marked(local.Symbol) && !IsCold(local.Symbol),
            _ => false,
        };

    public static bool Marked(ISymbol symbol)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            if (
                attribute.AttributeClass is { } type
                && (
                    Symbols.IsTralysAnalyzersType(type, FramePath)
                    || Carries(type.OriginalDefinition, FramePath)
                )
            )
                return true;
        }
        return false;
    }

    static bool Carries(ISymbol symbol, string attribute)
    {
        foreach (var data in symbol.GetAttributes())
        {
            if (data.AttributeClass is { } type && Symbols.IsTralysAnalyzersType(type, attribute))
                return true;
        }
        return false;
    }

    // A marked attribute class roots what carries it, not its own members.
    static bool MarkedOrInherited(ISymbol symbol)
    {
        if (symbol is INamedTypeSymbol type && IsAttribute(type))
            return false;
        for (var s = symbol; s is not null; s = Overridden(s))
        {
            if (Marked(s) || Implemented(s).Any(Marked))
                return true;
        }
        return false;
    }

    static bool IsAttribute(INamedTypeSymbol type)
    {
        for (var at = type.BaseType; at is not null; at = at.BaseType)
        {
            if (at.IsDefinition("System.Attribute"))
                return true;
        }
        return false;
    }

    static ISymbol? Overridden(ISymbol symbol) =>
        symbol switch
        {
            IMethodSymbol method => method.OverriddenMethod,
            IPropertySymbol property => property.OverriddenProperty,
            _ => null,
        };

    static IEnumerable<ISymbol> Implemented(ISymbol symbol)
    {
        ImmutableArray<ISymbol> explicitly;
        switch (symbol)
        {
            case IMethodSymbol method:
                explicitly = method.ExplicitInterfaceImplementations.CastArray<ISymbol>();
                break;
            case IPropertySymbol property:
                explicitly = property.ExplicitInterfaceImplementations.CastArray<ISymbol>();
                break;
            default:
                yield break;
        }
        foreach (var member in explicitly)
            yield return member;

        var type = symbol.ContainingType;
        foreach (var contract in type.AllInterfaces)
        {
            foreach (var member in contract.GetMembers(symbol.Name))
            {
                if (
                    SymbolEqualityComparer.Default.Equals(
                        type.FindImplementationForInterfaceMember(member),
                        symbol
                    )
                )
                    yield return member;
            }
        }
    }
}
