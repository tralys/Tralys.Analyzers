using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Tralys.Analyzers;

/// <summary>A member marked <c>[OwnedBy]</c> is one step of a protocol its owners run, so it is reached only from an owner type, or from
/// the owner members named, and a new path cannot sequence the protocol by hand (TRA0006). An owner member name must name exactly one
/// member (TRA0007).</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class OwnedByAnalyzer : DiagnosticAnalyzer
{
    internal static readonly DiagnosticDescriptor OwnedElsewhere = new(
        "TRA0006",
        "Owned step reached outside its owner",
        "'{0}' is a step its owners run ({1}); reach it through them, so no path sequences the protocol by hand",
        "Tralys.Analyzers",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.NotConfigurable
    );

    internal static readonly DiagnosticDescriptor AmbiguousOwner = new(
        "TRA0007",
        "Owner name does not name exactly one member",
        "'{0}' names {1} members of '{2}' as an owner; give the owner a name of its own, so the owned step admits exactly that member",
        "Tralys.Analyzers",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.NotConfigurable
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [OwnedElsewhere, AmbiguousOwner];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(CheckOwners, SymbolKind.Method, SymbolKind.Property);
        context.RegisterOperationAction(
            Analyze,
            OperationKind.Invocation,
            OperationKind.MethodReference,
            OperationKind.PropertyReference,
            OperationKind.ObjectCreation,
            OperationKind.Unary,
            OperationKind.Binary,
            OperationKind.Conversion,
            OperationKind.Increment,
            OperationKind.Decrement,
            OperationKind.CompoundAssignment
        );
    }

    static void CheckOwners(SymbolAnalysisContext context)
    {
        foreach (var mark in Own(context.Symbol))
        {
            var (owners, members) = Read(mark);
            foreach (var owner in owners)
            {
                foreach (var member in members)
                {
                    var count = owner
                        .GetMembers(member)
                        .Count(m =>
                            m
                                is IMethodSymbol { MethodKind: MethodKind.Ordinary }
                                    or IPropertySymbol
                        );
                    if (count == 1)
                        continue;
                    context.ReportDiagnostic(
                        Diagnostic.Create(
                            AmbiguousOwner,
                            mark.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken)
                                .GetLocation()
                                ?? context.Symbol.Locations.FirstOrDefault()
                                ?? Location.None,
                            member,
                            count,
                            owner.Name
                        )
                    );
                }
            }
        }
    }

    static void Analyze(OperationAnalysisContext context)
    {
        if (context.Operation is IMethodReferenceOperation reference)
            Check(context, reference.Method);
        else
        {
            foreach (var callee in Callees(context.Operation))
                Check(context, callee);
        }
    }

    static void Check(OperationAnalysisContext context, IMethodSymbol method)
    {
        var definition = (method.ReducedFrom ?? method).OriginalDefinition;
        var marks = Marks(definition);
        if (marks.Count == 0)
            return;
        var caller = MemberOf(context.ContainingSymbol);
        if (marks.Any(mark => Allows(mark, caller)))
            return;
        context.ReportDiagnostic(
            Diagnostic.Create(
                OwnedElsewhere,
                context.Operation.Syntax.GetLocation(),
                definition.ContainingType.Name
                    + "."
                    + (definition.AssociatedSymbol ?? definition).Name,
                string.Join(", ", marks.Select(Describe))
            )
        );
    }

    static List<AttributeData> Marks(IMethodSymbol method) =>
        [.. Own(method), .. method.AssociatedSymbol is { } property ? Own(property) : []];

    // By name: each assembly holds its own embedded copy, so a mark read from a reference is another type.
    static IEnumerable<AttributeData> Own(ISymbol symbol) =>
        symbol
            .GetAttributes()
            .Where(a =>
                a.AttributeClass is { Name: "OwnedByAttribute" } attribute
                && attribute.ContainingNamespace.ToDisplayString() == "Tralys.Analyzers"
            );

    static ISymbol MemberOf(ISymbol symbol)
    {
        while (
            symbol
                is IMethodSymbol
                {
                    MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction
                }
        )
            symbol = symbol.ContainingSymbol;
        return symbol is IMethodSymbol { AssociatedSymbol: { } associated } ? associated : symbol;
    }

    static bool Allows(AttributeData mark, ISymbol caller)
    {
        var (owners, members) = Read(mark);
        for (var type = caller.ContainingType; type is not null; type = type.ContainingType)
        {
            foreach (var owner in owners)
            {
                if (
                    SymbolEqualityComparer.Default.Equals(
                        type.OriginalDefinition,
                        owner.OriginalDefinition
                    ) && (members.IsEmpty || members.Contains(caller.Name))
                )
                    return true;
            }
        }
        return false;
    }

    static (ImmutableArray<INamedTypeSymbol> Owners, ImmutableArray<string> Members) Read(
        AttributeData mark
    )
    {
        var arguments = mark.ConstructorArguments;
        if (arguments.Length == 0)
            return ([], []);
        if (arguments[0].Kind == TypedConstantKind.Array)
            return ([.. arguments[0].Values.Select(v => v.Value).OfType<INamedTypeSymbol>()], []);
        var members =
            arguments.Length > 1 ? arguments[1].Values.Select(v => v.Value).OfType<string>() : [];
        return (arguments[0].Value is INamedTypeSymbol owner ? [owner] : [], [.. members]);
    }

    static string Describe(AttributeData mark)
    {
        var (owners, members) = Read(mark);
        var types = string.Join(", ", owners.Select(o => o.Name));
        return members.IsEmpty ? types : $"{types}.{{{string.Join(", ", members)}}}";
    }

    static IEnumerable<IMethodSymbol> Callees(IOperation operation)
    {
        switch (operation)
        {
            case IInvocationOperation
            {
                TargetMethod.MethodKind: not MethodKind.DelegateInvoke
            } invocation:
                yield return invocation.TargetMethod;
                break;
            case IPropertyReferenceOperation property:
                foreach (var accessor in Accessors(property))
                    yield return accessor;
                break;
            case IObjectCreationOperation { Constructor: { } constructor }:
                yield return constructor;
                break;
            case IUnaryOperation { OperatorMethod: { } unary }:
                yield return unary;
                break;
            case IBinaryOperation { OperatorMethod: { } binary }:
                yield return binary;
                break;
            case IConversionOperation { OperatorMethod: { } conversion }:
                yield return conversion;
                break;
            case IIncrementOrDecrementOperation { OperatorMethod: { } step }:
                yield return step;
                break;
            case ICompoundAssignmentOperation { OperatorMethod: { } compound }:
                yield return compound;
                break;
        }
    }

    static IEnumerable<IMethodSymbol> Accessors(IPropertyReferenceOperation reference)
    {
        var property = reference.Property;
        if (property.ReturnsByRef || property.ReturnsByRefReadonly)
        {
            if (property.GetMethod is { } byRef)
                yield return byRef;
            yield break;
        }
        var parent = reference.Parent;
        var assigned =
            parent is ISimpleAssignmentOperation simple && simple.Target == reference
            || DeconstructedInto(reference);
        var both =
            parent is ICompoundAssignmentOperation compound && compound.Target == reference
            || parent is IIncrementOrDecrementOperation step && step.Target == reference
            || parent is ICoalesceAssignmentOperation coalesce && coalesce.Target == reference;
        if ((!assigned || both) && property.GetMethod is { } get)
            yield return get;
        if ((assigned || both) && property.SetMethod is { } set)
            yield return set;
    }

    static bool DeconstructedInto(IOperation reference)
    {
        var target = reference;
        while (target.Parent is ITupleOperation tuple)
            target = tuple;
        return target.Parent is IDeconstructionAssignmentOperation deconstruction
            && deconstruction.Target == target;
    }
}
