using Microsoft.CodeAnalysis;

namespace Tralys.Analyzers;

sealed class Dispatches(IAssemblySymbol assembly, IEnumerable<INamedTypeSymbol> types)
{
    Dictionary<ISymbol, List<INamedTypeSymbol>>? _implementers;
    Dictionary<ISymbol, List<INamedTypeSymbol>>? _derived;

    public IEnumerable<IMethodSymbol> Of(IMethodSymbol method, ITypeSymbol receiver)
    {
        var contract = method.ContainingType;
        foreach (var type in Candidates(contract, receiver))
        {
            if (contract.TypeKind != TypeKind.Interface)
            {
                yield return MostDerived(method, type);
                continue;
            }
            foreach (var implemented in type.AllInterfaces)
            {
                if (!Unifies(implemented, contract))
                    continue;
                foreach (var member in implemented.GetMembers(method.Name))
                {
                    if (
                        member is IMethodSymbol slot
                        && SymbolEqualityComparer.Default.Equals(
                            slot.OriginalDefinition,
                            method.OriginalDefinition
                        )
                        && type.FindImplementationForInterfaceMember(slot)
                            is IMethodSymbol implementation
                    )
                        yield return MostDerived(implementation, type);
                }
            }
        }
    }

    IEnumerable<INamedTypeSymbol> Candidates(INamedTypeSymbol contract, ITypeSymbol receiver)
    {
        if (
            receiver is INamedTypeSymbol { TypeKind: not TypeKind.Interface } exact
            && (exact.IsValueType || exact.IsSealed)
        )
        {
            if (SymbolEqualityComparer.Default.Equals(exact.ContainingAssembly, assembly))
                yield return exact;
            yield break;
        }
        var index =
            contract.TypeKind == TypeKind.Interface
                ? _implementers ??= Index(static type => type.AllInterfaces)
                : _derived ??= Index(Bases);
        if (!index.TryGetValue(contract.OriginalDefinition, out var known))
            yield break;
        foreach (var type in known)
        {
            if (CanBe(type, receiver))
                yield return type;
        }
    }

    Dictionary<ISymbol, List<INamedTypeSymbol>> Index(
        Func<INamedTypeSymbol, IEnumerable<INamedTypeSymbol>> keys
    )
    {
        var index = new Dictionary<ISymbol, List<INamedTypeSymbol>>(SymbolEqualityComparer.Default);
        foreach (var type in types)
        {
            foreach (var key in keys(type))
            {
                if (!index.TryGetValue(key.OriginalDefinition, out var list))
                    index.Add(key.OriginalDefinition, list = []);
                list.Add(type);
            }
        }
        return index;
    }

    static IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol type)
    {
        for (var at = type; at is not null; at = at.BaseType)
            yield return at;
    }

    static bool CanBe(INamedTypeSymbol type, ITypeSymbol receiver)
    {
        switch (receiver)
        {
            case ITypeParameterSymbol parameter:
                foreach (var constraint in parameter.ConstraintTypes)
                {
                    if (!CanBe(type, constraint))
                        return false;
                }
                return true;
            case INamedTypeSymbol { TypeKind: TypeKind.Interface }:
                foreach (var implemented in type.AllInterfaces)
                {
                    if (Unifies(implemented, receiver))
                        return true;
                }
                return false;
            default:
                foreach (var at in Bases(type))
                {
                    if (Unifies(at, receiver))
                        return true;
                }
                return false;
        }
    }

    static bool Unifies(ITypeSymbol a, ITypeSymbol b)
    {
        switch (a, b)
        {
            case (ITypeParameterSymbol, _) or (_, ITypeParameterSymbol):
                return true;
            case (INamedTypeSymbol x, INamedTypeSymbol y):
                if (
                    !SymbolEqualityComparer.Default.Equals(
                        x.OriginalDefinition,
                        y.OriginalDefinition
                    )
                )
                    return false;
                for (var i = 0; i < x.TypeArguments.Length; i++)
                {
                    if (!Unifies(x.TypeArguments[i], y.TypeArguments[i]))
                        return false;
                }
                return x.ContainingType is not { } outer
                    || y.ContainingType is not { } other
                    || Unifies(outer, other);
            case (IArrayTypeSymbol x, IArrayTypeSymbol y):
                return x.Rank == y.Rank && Unifies(x.ElementType, y.ElementType);
            default:
                return SymbolEqualityComparer.Default.Equals(a, b);
        }
    }

    // The interface map names the slot a base declares, and a virtual call runs the type's last override of it.
    static IMethodSymbol MostDerived(IMethodSymbol slot, INamedTypeSymbol type)
    {
        if (
            slot
                is { IsStatic: true }
                    or { IsSealed: true }
                    or { IsVirtual: false, IsAbstract: false, IsOverride: false }
            || slot.ContainingType.TypeKind != TypeKind.Class
        )
            return slot;
        var declarer = slot.ContainingType.OriginalDefinition;
        foreach (var at in Bases(type))
        {
            if (SymbolEqualityComparer.Default.Equals(at.OriginalDefinition, declarer))
                break;
            foreach (var member in at.GetMembers(slot.Name))
            {
                if (
                    member is IMethodSymbol { IsOverride: true } candidate
                    && Overrides(candidate, slot)
                )
                    return candidate;
            }
        }
        return slot;
    }

    static bool Overrides(IMethodSymbol method, IMethodSymbol slot)
    {
        for (var overridden = method.OverriddenMethod; overridden is not null; )
        {
            if (
                SymbolEqualityComparer.Default.Equals(
                    overridden.OriginalDefinition,
                    slot.OriginalDefinition
                )
            )
                return true;
            overridden = overridden.OverriddenMethod;
        }
        return false;
    }
}
