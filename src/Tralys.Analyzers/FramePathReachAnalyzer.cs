using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Tralys.Analyzers;

/// <summary>Holds every member a frame path calls in its own compilation to <see cref="FramePathAnalyzer"/>'s bans
/// (TRA0008–TRA0013): a method, accessor, indexer, constructor, operator or local function that a frame-path member
/// calls, directly or through other members of the compilation, reports what it allocates under the same rule, naming
/// the frame-path member that reaches it. A call through an interface member, or to a virtual or abstract member,
/// also reaches every implementation or override of it in the compilation that its receiver can be: any type the
/// receiver's static type names, derives from or implements, or satisfies the constraints of a type parameter, a
/// static abstract member called through one included. A method group converted to a marked delegate type or passed
/// to a marked parameter is a frame path the way such a lambda is: the method of the compilation it names is held to
/// the bans and reaches what it calls, and so is every implementation or override of it that its receiver can be.
/// Otherwise only calls reach: a method group, an event handler or a lambda carries none of what it would run, and
/// neither a call into another assembly nor one that builds what a <c>throw</c> throws, which runs only as the frame
/// faults, is followed; nor is a member marked <c>[ColdPath]</c>, and a call through a cold interface or virtual
/// member reaches none of its implementations.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FramePathReachAnalyzer : DiagnosticAnalyzer
{
    static readonly ImmutableDictionary<string, DiagnosticDescriptor> Reached =
        FramePathAnalyzer.Rules.ToImmutableDictionary(
            rule => rule.Id,
            rule =>
                FramePathAnalyzer.Rule(
                    rule.Id,
                    rule.Title.ToString(CultureInfo.InvariantCulture),
                    "{0} (on the frame path: {1})",
                    compilationEnd: true
                )
        );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [.. Reached.Values];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var graph = new CallGraph(start.Compilation);
            start.RegisterOperationBlockAction(graph.Add);
            start.RegisterSymbolAction(graph.Add, SymbolKind.NamedType);
            start.RegisterCompilationEndAction(graph.Report);
        });
    }

    readonly record struct Hook(IMethodSymbol Method, ITypeSymbol Receiver);

    sealed class SameHook : IEqualityComparer<Hook>
    {
        public static readonly SameHook Instance = new();

        public bool Equals(Hook x, Hook y) =>
            SymbolEqualityComparer.Default.Equals(x.Method, y.Method)
            && SymbolEqualityComparer.Default.Equals(x.Receiver, y.Receiver);

        public int GetHashCode(Hook hook) =>
            unchecked(
                SymbolEqualityComparer.Default.GetHashCode(hook.Method) * 31
                + SymbolEqualityComparer.Default.GetHashCode(hook.Receiver)
            );
    }

    sealed class Member(ISymbol symbol, bool root, bool cold)
    {
        public ISymbol Symbol => symbol;

        public bool Root { get; set; } = root;

        // An extension property's accessor implementation has no property to carry its [ColdPath].
        public bool Cold { get; set; } = cold;

        public List<ISymbol> Calls { get; } = [];

        public List<Hook> Hooks { get; } = [];

        public List<Diagnostic> Bans { get; } = [];
    }

    sealed class CallGraph(Compilation compilation)
    {
        readonly IAssemblySymbol _assembly = compilation.Assembly;
        readonly Calls _calls = new(compilation);
        readonly ConcurrentBag<Member> _members = [];
        readonly ConcurrentBag<ISymbol> _initializers = [];
        readonly ConcurrentBag<ISymbol> _chained = [];
        readonly ConcurrentBag<ISymbol> _carried = [];
        readonly ConcurrentBag<Hook> _carriedHooks = [];
        readonly ConcurrentBag<INamedTypeSymbol> _types = [];

        public void Add(SymbolAnalysisContext context)
        {
            if (
                context.Symbol is INamedTypeSymbol
                {
                    TypeKind: TypeKind.Class or TypeKind.Struct
                } type
            )
                _types.Add(type);
        }

        public void Add(OperationBlockAnalysisContext context)
        {
            if (
                context.OwningSymbol is not (IMethodSymbol or IFieldSymbol or IPropertySymbol)
                || Normalize(context.OwningSymbol) is not { } owner
            )
                return;
            var member = new Member(
                owner,
                FramePaths.OnFramePath(context.OwningSymbol),
                FramePaths.IsCold(context.OwningSymbol)
            );
            _members.Add(member);
            var bans = !member.Root && !context.IsGeneratedCode;
            foreach (var block in context.OperationBlocks)
                Visit(block, member, bans, follows: true);

            switch (owner)
            {
                case IFieldSymbol { IsStatic: false } or IPropertySymbol { IsStatic: false }:
                    _initializers.Add(owner);
                    break;
                case IMethodSymbol { MethodKind: MethodKind.Constructor } constructor
                    when ChainsToThis(constructor, context.OperationBlocks):
                    _chained.Add(owner);
                    break;
            }
        }

        // Null inside a lambda that is no carrier, whose body runs later if ever.
        void Visit(IOperation operation, Member? member, bool bans, bool follows)
        {
            switch (operation)
            {
                case IAttributeOperation or INameOfOperation:
                    return;
                case IAnonymousFunctionOperation lambda:
                    if (member is not null && bans)
                        FramePathAnalyzer.Check(lambda, member.Bans.Add);
                    if (FramePaths.IsCarrier(lambda))
                    {
                        member = new Member(lambda.Symbol, root: true, cold: false);
                        _members.Add(member);
                        bans = false;
                        follows = true;
                    }
                    else
                        member = null;
                    break;
                case ILocalFunctionOperation local:
                    var root = FramePaths.IsRoot(local);
                    if (member is not null || root)
                    {
                        member = new Member(
                            Symbols.Definition(local.Symbol),
                            root,
                            FramePaths.IsCold(local.Symbol)
                        );
                        _members.Add(member);
                        bans &= !root;
                        follows = true;
                    }
                    break;
                default:
                    if (
                        operation
                            is IDelegateCreationOperation
                            {
                                Target: IMethodReferenceOperation reference,
                            } creation
                        && FramePaths.IsCarrier(creation)
                    )
                        Carry(
                            new Call(
                                reference.Method,
                                Calls.On(reference.Instance, reference.ConstrainedToType)
                            )
                        );
                    if (member is null)
                        break;
                    if (bans)
                        FramePathAnalyzer.Check(operation, member.Bans.Add);
                    if (operation is IThrowOperation)
                        follows = false;
                    else if (follows)
                    {
                        foreach (var call in _calls.Of(operation))
                        {
                            if (Normalize(call.Method) is { } callee)
                                member.Calls.Add(callee);
                            if (Dispatched(call) is { } hook)
                                member.Hooks.Add(hook);
                        }
                    }
                    break;
            }
            foreach (var child in operation.ChildOperations)
                Visit(child, member, bans, follows);
        }

        void Carry(Call call)
        {
            if (Normalize(call.Method) is { } method)
                _carried.Add(method);
            if (Dispatched(call) is { } hook)
                _carriedHooks.Add(hook);
        }

        // A value or a sealed class runs the override the call already names.
        static Hook? Dispatched(Call call) =>
            call is { Receiver: { } receiver, Method: var method }
            && (
                method.ContainingType.TypeKind == TypeKind.Interface
                    ? method.IsAbstract || method.IsVirtual
                    : method.ContainingType.TypeKind == TypeKind.Class
                        && method is { IsStatic: false, IsSealed: false }
                        && (method.IsVirtual || method.IsAbstract || method.IsOverride)
                        && (
                            receiver is ITypeParameterSymbol
                            || receiver is { IsValueType: false, IsSealed: false }
                        )
            )
                ? new Hook(method, receiver)
                : null;

        ISymbol? Normalize(ISymbol? symbol)
        {
            switch (symbol)
            {
                case IMethodSymbol method:
                    symbol = Symbols.Implemented(method);
                    break;
                case IPropertySymbol property:
                    symbol =
                        property.OriginalDefinition.PartialImplementationPart
                        ?? property.OriginalDefinition;
                    break;
                case IFieldSymbol field:
                    symbol = field.OriginalDefinition;
                    break;
                default:
                    return null;
            }
            return SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, _assembly)
                ? symbol
                : null;
        }

        static bool ChainsToThis(IMethodSymbol constructor, ImmutableArray<IOperation> blocks)
        {
            foreach (var block in blocks)
            {
                if (block is not IConstructorBodyOperation { Initializer: { } initializer })
                    continue;
                foreach (var operation in initializer.DescendantsAndSelf())
                {
                    if (
                        operation
                            is IInvocationOperation
                            {
                                TargetMethod: { MethodKind: MethodKind.Constructor } target,
                            }
                        && SymbolEqualityComparer.Default.Equals(
                            target.ContainingType.OriginalDefinition,
                            constructor.ContainingType.OriginalDefinition
                        )
                    )
                        return true;
                }
            }
            return false;
        }

        public void Report(CompilationAnalysisContext context)
        {
            var members = new Dictionary<ISymbol, Member>(SymbolEqualityComparer.Default);
            foreach (var member in _members)
            {
                if (!members.TryGetValue(member.Symbol, out var known))
                {
                    members.Add(member.Symbol, member);
                    continue;
                }
                known.Root |= member.Root;
                known.Cold |= member.Cold;
                known.Calls.AddRange(member.Calls);
                known.Hooks.AddRange(member.Hooks);
                known.Bans.AddRange(member.Bans);
            }

            var dispatches = new Dispatches(_assembly, _types);
            var targets = new Dictionary<Hook, List<ISymbol>>(SameHook.Instance);

            var initializers = new Dictionary<ISymbol, List<ISymbol>>(
                SymbolEqualityComparer.Default
            );
            foreach (var initializer in _initializers)
            {
                if (!initializers.TryGetValue(initializer.ContainingType, out var list))
                    initializers.Add(initializer.ContainingType, list = []);
                list.Add(initializer);
            }
            var chained = new HashSet<ISymbol>(_chained, SymbolEqualityComparer.Default);

            var roots = new List<Member>();
            foreach (var member in members.Values)
            {
                if (member.Root)
                    roots.Add(member);
            }
            roots.Sort(static (a, b) => Symbols.Order(a.Symbol, b.Symbol));

            var reachedFrom = new Dictionary<ISymbol, ISymbol?>(SymbolEqualityComparer.Default);
            var queue = new Queue<ISymbol>();
            foreach (var root in roots)
            {
                reachedFrom.Add(root.Symbol, null);
                queue.Enqueue(root.Symbol);
            }

            var carried = new List<ISymbol>(_carried);
            foreach (var hook in _carriedHooks)
                carried.AddRange(Targets(hook));
            carried.Sort(Symbols.Order);
            foreach (var symbol in carried)
                Reach(symbol, null);

            while (queue.Count > 0)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                var caller = queue.Dequeue();
                if (members.TryGetValue(caller, out var member))
                {
                    foreach (var callee in member.Calls)
                        Reach(callee, caller);
                    foreach (var hook in member.Hooks)
                    {
                        foreach (var method in Targets(hook))
                            Reach(method, caller);
                    }
                }
                if (
                    caller is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor
                    && !chained.Contains(constructor)
                )
                {
                    if (initializers.TryGetValue(constructor.ContainingType, out var fields))
                    {
                        foreach (var field in fields)
                            Reach(field, caller);
                    }
                    if (constructor.IsImplicitlyDeclared)
                    {
                        foreach (
                            var inherited in constructor
                                .ContainingType
                                .BaseType
                                ?.InstanceConstructors
                                ?? []
                        )
                        {
                            if (inherited.Parameters.IsEmpty && Normalize(inherited) is { } chain)
                                Reach(chain, caller);
                        }
                    }
                }
            }

            foreach (var reached in reachedFrom)
            {
                if (
                    !members.TryGetValue(reached.Key, out var member)
                    || member.Root
                    || member.Bans.Count == 0
                )
                    continue;
                var path = Path(reached.Key, reachedFrom);
                foreach (var ban in member.Bans)
                    context.ReportDiagnostic(
                        Diagnostic.Create(
                            Reached[ban.Id],
                            ban.Location,
                            ban.GetMessage(CultureInfo.InvariantCulture),
                            path
                        )
                    );
            }

            // A call through a cold member stops there, whatever implements it.
            List<ISymbol> Targets(Hook hook)
            {
                if (targets.TryGetValue(hook, out var known))
                    return known;
                var methods = new List<ISymbol>();
                if (!Cold(Normalize(hook.Method) ?? Symbols.Definition(hook.Method)))
                {
                    foreach (var method in dispatches.Of(hook.Method, hook.Receiver))
                    {
                        if (Normalize(method) is { } implementation)
                            methods.Add(implementation);
                    }
                    methods.Sort(Symbols.Order);
                }
                targets.Add(hook, methods);
                return methods;
            }

            bool Cold(ISymbol symbol) =>
                members.TryGetValue(symbol, out var known) ? known.Cold : FramePaths.IsCold(symbol);

            void Reach(ISymbol callee, ISymbol? caller)
            {
                if (reachedFrom.ContainsKey(callee) || Cold(callee))
                    return;
                reachedFrom.Add(callee, caller);
                queue.Enqueue(callee);
            }
        }

        static string Path(ISymbol reached, Dictionary<ISymbol, ISymbol?> reachedFrom)
        {
            var names = new List<string>();
            for (ISymbol? symbol = reached; symbol is not null; symbol = reachedFrom[symbol])
                names.Add(Symbols.Name(symbol));
            names.Reverse();
            return string.Join(" → ", names);
        }
    }
}
