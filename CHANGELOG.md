# Changelog

All notable changes to this project are documented here.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project
adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.4.0] - 2026-12-18

### Changed

- A call from a frame path through an interface member, or to a virtual or abstract member on any receiver, reaches
  every implementation or override in the compilation that the receiver can be, as one on `this` already did: a type
  the receiver's static type names, derives from or implements, or one that satisfies a type parameter's constraints,
  which a static abstract member or operator called through one reaches too. A `foreach` over a struct enumerator
  reaches its `Dispose`, and a `using` on an interface reaches every `Dispose` of a type implementing it. A call into
  another assembly is still not followed, so a mark on an interface member is needed only where its implementations
  live in assemblies that never call it. Code that built may now fail TRA0008–TRA0013.
- `[ColdPath]` on an interface, virtual or abstract member stops the reach through a call to it, as it does on any
  other member: none of its implementations or overrides is reached through it.

## [0.3.0] - 2026-12-18

### Added

- `[FramePath]` marks code that runs every frame, and TRA0008–TRA0013 reject LINQ, iterators and allocating
  enumerators, `params` arrays, string concatenation, capturing delegates and boxing in it and in every member of the
  compilation it calls. The rules and the `[FramePath]` and `[ColdPath]` markers come from Tralys.Ui, whose
  TRL2001–TRL2006 they replace, and the package generates both markers into each assembly that uses it. Unlike
  Tralys.Ui's:
  - a member carrying an attribute whose class is marked `[FramePath]` is a frame path;
  - a call on `this` to a virtual or abstract member reaches every override in the compilation that `this` can be;
  - a method group converted to a marked delegate type or passed to a marked parameter makes the method it names a
    frame path, as a lambda there is one;
  - `[ColdPath]` on a frame-path member, an override of one included, takes it off the frame path and stops the reach
    through it;
  - `Enum.HasFlag` is not reported as boxing, since the JIT removes both boxes.

## [0.2.0] - 2026-12-04

### Added

- `[OwnedBy]` marks a protocol step its owners run; TRA0006 rejects a call, method reference or property access from
  outside its owners, and TRA0007 an owner member name that names no member or several. The package generates the
  attribute into each assembly that uses it.

### Fixed

- TRA0002 missed a suppression that passed `checkId` by name ahead of `category`; it now reads the rule id by parameter.

## [0.1.0] - 2026-11-23

### Changed

- The first stable release. The rules are unchanged from 0.1.0-preview.1.

## [0.1.0-preview.1] - 2026-11-20

### Added

- TRA0001 rejects every null-forgiving operator; `#pragma`, `<NoWarn>` and `.editorconfig` cannot switch it off.
- TRA0002 rejects a `[SuppressMessage]` or `[UnconditionalSuppressMessage]` naming TRA0001, TRA0003, TRA0004 or
  TRA0005.
- TRA0003 rejects switching the compiler's null checks off in source: `#nullable disable`, a `#pragma warning
  disable` of a nullable warning, `nullable` or everything, or an `.editorconfig` severity lowering one.
- TRA0004 rejects switching them off for the project: `Nullable` other than `enable`, warning level 0, `NoWarn`,
  `WarningsNotAsErrors` or a global config lowering a nullable warning.
- TRA0005 rejects `[AllowNull]` or `[NotNull]` on a field or auto-property.
