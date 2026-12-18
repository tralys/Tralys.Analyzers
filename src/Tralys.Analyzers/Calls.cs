using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Tralys.Analyzers;

readonly record struct Call(IMethodSymbol Method, IOperation? Receiver);

sealed class Calls(Compilation compilation)
{
    readonly IMethodSymbol? _dispose = compilation
        .GetSpecialType(SpecialType.System_IDisposable)
        .GetMembers("Dispose")
        .OfType<IMethodSymbol>()
        .FirstOrDefault();

    public IEnumerable<Call> Of(IOperation operation)
    {
        switch (operation)
        {
            case IInvocationOperation invocation:
                yield return new(invocation.TargetMethod, invocation.Instance);
                break;
            case IObjectCreationOperation { Constructor: { } constructor }:
                yield return new(constructor, null);
                break;
            case IPropertyReferenceOperation reference:
                foreach (var call in Accessed(reference, reference.Property, reference.Instance))
                    yield return call;
                break;
            case IImplicitIndexerReferenceOperation indexer:
                if (indexer.LengthSymbol is IPropertySymbol { GetMethod: { } length })
                    yield return new(length, indexer.Instance);
                if (indexer.IndexerSymbol is IPropertySymbol property)
                {
                    foreach (var call in Accessed(indexer, property, indexer.Instance))
                        yield return call;
                }
                else if (indexer.IndexerSymbol is IMethodSymbol method)
                    yield return new(method, indexer.Instance);
                break;
            case IDeconstructionAssignmentOperation
            {
                Syntax: AssignmentExpressionSyntax syntax,
            } deconstruction when deconstruction.SemanticModel is { } model:
                foreach (var method in Deconstructed(model.GetDeconstructionInfo(syntax)))
                    yield return new(method, null);
                break;
            case IRecursivePatternOperation { DeconstructSymbol: IMethodSymbol deconstruct }:
                yield return new(deconstruct, null);
                break;
            case IWithOperation { CloneMethod.ContainingType: var record }
                when CopyConstructor(record) is { } copy:
                yield return new(copy, null);
                break;
            case ICollectionExpressionOperation { ConstructMethod: { } construct }:
                yield return new(construct, null);
                break;
            case IEventAssignmentOperation
            {
                EventReference: IEventReferenceOperation { Event: var e } reference,
            } assignment when (assignment.Adds ? e.AddMethod : e.RemoveMethod) is { } accessor:
                yield return new(accessor, reference.Instance);
                break;
            case IBinaryOperation { OperatorMethod: { } method } binary:
                yield return Operator(method, binary.LeftOperand);
                break;
            case IUnaryOperation { OperatorMethod: { } method } unary:
                yield return Operator(method, unary.Operand);
                break;
            case IIncrementOrDecrementOperation { OperatorMethod: { } method } step:
                yield return Operator(method, step.Target);
                break;
            case ICompoundAssignmentOperation compound:
                if (compound.InConversion.MethodSymbol is { } into)
                    yield return new(into, null);
                if (compound.OperatorMethod is { } op)
                    yield return Operator(op, compound.Target);
                if (compound.OutConversion.MethodSymbol is { } back)
                    yield return new(back, null);
                break;
            case IConversionOperation { OperatorMethod: { } method }:
                yield return new(method, null);
                break;
            case IForEachLoopOperation { Syntax: CommonForEachStatementSyntax syntax } loop
                when loop.SemanticModel is { } model:
                foreach (var call in Iterated(loop, syntax, model))
                    yield return call;
                break;
            case IUsingOperation @using:
                foreach (var dispose in Disposed(@using.Resources))
                    yield return new(dispose, null);
                break;
            case IUsingDeclarationOperation declaration:
                foreach (var dispose in Disposed(declaration.DeclarationGroup))
                    yield return new(dispose, null);
                break;
        }
    }

    static Call Operator(IMethodSymbol method, IOperation target) =>
        new(method, method.IsStatic ? null : target);

    static IEnumerable<Call> Accessed(
        IOperation reference,
        IPropertySymbol property,
        IOperation? instance
    )
    {
        var (reads, writes) = Uses(reference, property);
        if (reads && property.GetMethod is { } get)
            yield return new(get, instance);
        if (writes && property.SetMethod is { } set)
            yield return new(set, instance);
    }

    static (bool Reads, bool Writes) Uses(IOperation reference, IPropertySymbol property)
    {
        if (property.ReturnsByRef)
            return (true, false);
        IOperation target = reference;
        var parent = reference.Parent;
        while (parent is ITupleOperation)
        {
            target = parent;
            parent = parent.Parent;
        }
        return parent switch
        {
            IDeconstructionAssignmentOperation deconstruction
                when target != reference && deconstruction.Target == target => (false, true),
            ISimpleAssignmentOperation assignment when assignment.Target == reference =>
                assignment.IsRef ? (true, false) : (false, true),
            ICompoundAssignmentOperation compound when compound.Target == reference => (true, true),
            ICoalesceAssignmentOperation coalesce when coalesce.Target == reference => (true, true),
            IIncrementOrDecrementOperation => (true, true),
            _ => (true, false),
        };
    }

    static IEnumerable<IMethodSymbol> Deconstructed(DeconstructionInfo info)
    {
        if (info.Method is { } method)
            yield return method;
        foreach (var nested in info.Nested)
        {
            foreach (var inner in Deconstructed(nested))
                yield return inner;
        }
    }

    static IMethodSymbol? CopyConstructor(INamedTypeSymbol record)
    {
        foreach (var constructor in record.InstanceConstructors)
        {
            if (
                constructor is { IsImplicitlyDeclared: false, Parameters.Length: 1 }
                && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, record)
            )
                return constructor;
        }
        return null;
    }

    static IEnumerable<Call> Iterated(
        IForEachLoopOperation loop,
        CommonForEachStatementSyntax syntax,
        SemanticModel model
    )
    {
        var info = model.GetForEachStatementInfo(syntax);
        if (info.GetEnumeratorMethod is { } enumerator)
            yield return new(enumerator, loop.Collection);
        foreach (
            var method in new[]
            {
                info.MoveNextMethod,
                info.CurrentProperty?.GetMethod,
                info.DisposeMethod,
            }
        )
        {
            if (method is not null)
                yield return new(method, null);
        }
        if (syntax is ForEachVariableStatementSyntax variables)
        {
            foreach (var method in Deconstructed(model.GetDeconstructionInfo(variables)))
                yield return new(method, null);
        }
    }

    IEnumerable<IMethodSymbol> Disposed(IOperation resources)
    {
        if (resources is IVariableDeclarationGroupOperation group)
        {
            foreach (var declaration in group.Declarations)
            {
                foreach (var declarator in declaration.Declarators)
                {
                    foreach (var dispose in Disposed(declarator.Symbol.Type))
                        yield return dispose;
                }
            }
        }
        else if (resources.Type is { } type)
        {
            foreach (var dispose in Disposed(type))
                yield return dispose;
        }
    }

    IEnumerable<IMethodSymbol> Disposed(ITypeSymbol type)
    {
        if (
            _dispose is not null
            && type.FindImplementationForInterfaceMember(_dispose) is IMethodSymbol dispose
        )
            yield return dispose;
        else if (type.IsRefLikeType)
        {
            foreach (var member in type.GetMembers("Dispose"))
            {
                if (member is IMethodSymbol { IsStatic: false, Parameters.IsEmpty: true } method)
                    yield return method;
            }
        }
    }
}
