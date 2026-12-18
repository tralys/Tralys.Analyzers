# Tralys.Analyzers

Roslyn analyzers for rules that hold in any C# codebase.

```xml
<PackageReference Include="Tralys.Analyzers" Version="0.1.0" />
```

It is a development dependency, so it never reaches the consumers of a package that uses it.

## Rules

| Rule | Severity | Reports |
|---|---|---|
| TRA0001 | Error | A null-forgiving operator: `x!`, `null!`, `default!` |
| TRA0002 | Error | A `[SuppressMessage]` naming any other rule here |
| TRA0003 | Error | `#nullable disable`, a `#pragma` or `.editorconfig` severity that silences a nullable warning |
| TRA0004 | Error | `Nullable` not `enable`, warning level 0, `NoWarn`/`WarningsNotAsErrors` for a nullable warning |
| TRA0005 | Error | `[AllowNull]` or `[NotNull]` on a field or auto-property |
| TRA0006 | Error | A call, method reference or property access to an `[OwnedBy]` step from outside its owners |
| TRA0007 | Error | An `[OwnedBy]` owner member name that names no member, or several |
| TRA0008 | Error | LINQ on a frame path |
| TRA0009 | Error | An iterator or an allocating enumerator on a frame path |
| TRA0010 | Error | A `params` array allocated on a frame path |
| TRA0011 | Error | String concatenation or interpolation into a string on a frame path |
| TRA0012 | Error | A capturing lambda or a delegate over an instance on a frame path |
| TRA0013 | Error | Boxing on a frame path |

## The compiler's null checks stay on

`!` tells the compiler a value is not null without making it so. When that is wrong, the null surfaces as a
`NullReferenceException` somewhere else, and the compiler can no longer point at it. Switching the checks off for a
file or a project, or letting a field store a null its reads deny, hides the same thing more widely. Make the code say
what is true instead:

- a non-nullable type, or a `required` member;
- `[NotNullWhen]`, `[MemberNotNull]` and the other nullable attributes on the API that knows;
- a check where the null can occur: `value ?? throw new InvalidOperationException("why it cannot be null")`.

None of `#pragma warning disable`, `<NoWarn>`, an `.editorconfig` severity or `[SuppressMessage]` silences these
rules, and there is no allowance for existing code: a codebase fixes it before it takes the package.

TRA0005 allows `[AllowNull]` alongside `[MaybeNull]`, which is an honest nullable, and on storage typed by an open
type parameter, such as a pooled slot cleared to `default`, which C# has no other way to spell.

Generated code is not checked.

## A protocol step runs only through its owners

`[OwnedBy(typeof(Teardown))]` on a method, constructor or property makes it one step of a protocol `Teardown` runs:
anything outside `Teardown`, its nested types and its lambdas that calls it, takes it as a delegate or reads it fails
the build, so a new path goes through the owner instead of sequencing the steps by hand.
`[OwnedBy(typeof(Teardown), nameof(Teardown.Leave))]` admits only the members named. The package generates the attribute
into each assembly that uses it (`Tralys.Analyzers.OwnedByAttribute`), and a call from an assembly that references it is
held to it too.

## Code that runs every frame allocates nothing

`[FramePath]` marks code that runs every frame, and TRA0008–TRA0013 then reject what would allocate in it: LINQ,
iterators and allocating enumerators, `params` arrays, string concatenation, capturing delegates and boxing. What a
`throw` builds is exempt, since only a failure runs it, and so is `Enum.HasFlag`, whose boxes the JIT removes.

- On a member it marks that member, every override and interface implementation of it in any assembly, and its
  accessors; on a type, every member of the type.
- On an attribute class it marks every member that carries the attribute, so a library can make its per-frame hooks
  frame paths in its consumers' code.
- On a delegate type it marks every lambda converted to it, and on a parameter every lambda passed to it. A method
  group converted to it or passed to it marks the method it names, when that method is in the same compilation, and
  every override or implementation of it in the compilation that its receiver can be.
- Every member of the same compilation a frame path calls is held to the same rules, directly or through other members,
  and the report names the frame path that reaches it. A call through an interface member, or to a virtual or abstract
  member, also reaches every implementation or override in the compilation that its receiver can be: a base that seals
  its frame-path member and calls hooks holds the hooks' overrides, and a call through `IRule.Allow` on a field typed
  `IRule` holds every `Allow` of a type in the compilation that implements `IRule`. A delegate, a handler or a lambda
  is no call, and neither is one into another assembly; mark a hook `[FramePath]` itself when its implementations live
  in assemblies that never call it.

`[ColdPath]` marks a member that runs once for what it makes, such as a cache filled on first use, or a frame-path
member that only runs at startup. It is no frame path, even where it overrides one, and the reach stops at it: on an
interface or virtual member, a call through it reaches none of its implementations.

The package generates both attributes into each assembly that uses it (`Tralys.Analyzers.FramePathAttribute`,
`Tralys.Analyzers.ColdPathAttribute`), and a mark read from a referenced assembly counts as one.
