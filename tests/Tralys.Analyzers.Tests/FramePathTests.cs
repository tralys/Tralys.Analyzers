using Microsoft.CodeAnalysis;

namespace Tralys.Analyzers.Tests;

public sealed class FramePathTests
{
    static Task<IEnumerable<(string Id, int Line)>> Direct(
        string source,
        params MetadataReference[] references
    ) =>
        Harness.AnalyzeGenerated(
            new FramePathAnalyzer(),
            new AttributeSource(),
            source,
            references
        );

    static Task<IEnumerable<(string Id, int Line)>> Reached(string source) =>
        Harness.AnalyzeGenerated(new FramePathReachAnalyzer(), new AttributeSource(), source);

    [Test]
    public async Task Allocation_free_code_and_code_off_the_frame_path_are_not_reported()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using Tralys.Analyzers;

            class Hud
            {
                int _hp;
                List<int> _values = new();
                int[] _slots = new int[4];
                char[] _text = new char[16];

                [FramePath]
                int Frame()
                {
                    var total = 0;
                    foreach (var value in _values)
                        total += value;
                    foreach (var slot in _slots)
                        total += slot;
                    foreach (var letter in "hp")
                        total += letter;
                    _text.AsSpan().TryWrite($"{_hp}" + $"/{total}", out var written);
                    Func<int, int> twice = x => x * 2;
                    Action<Hud> raise = static hud => hud._hp++;
                    const string label = "hp" + ":";
                    const int bonus = 2;
                    Func<int, int> boosted = x => x + bonus;
                    var typed = _hp is IComparable _;
                    Spread(1, 2);
                    Each();
                    return Same(total, total) ? twice(total) : boosted(label.Length);
                }

                static bool Same<T>(T a, T b) where T : IEquatable<T> => a.Equals(b);

                static void Spread(params ReadOnlySpan<int> values) { }

                static void Each(params IEnumerable<int> values) { }

                int Setup() => _values.Where(v => v > _hp).Count();
            }
            """;

        await Assert.That(await Direct(source)).IsEmpty();
    }

    [Test]
    public async Task Each_ban_is_reported_on_the_line_it_is_written_under_its_own_rule()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Linq;
            using Tralys.Analyzers;

            class Hud
            {
                int _hp;
                float? _shrink;
                List<int> _values = new();
                IEnumerable<int> _sequence = new List<int>();

                [FramePath]
                void Frame(string name)
                {
                    var any = _values.Any();
                    foreach (var value in _sequence) { }
                    Log("hp", 1, 2);
                    var label = name + name;
                    var made = string.Create(null, $"{_hp}");
                    System.Action raise = () => _hp++;
                    object boxed = _hp;
                    var same = _shrink.Equals(_shrink);
                    var hits = 0;
                    void Hit() => hits++;
                    System.Action strike = () => Hit();
                    if (_hp is System.IComparable held) { }
                    if (_hp is System.IComparable { }) { }
                    Gather(1, 2);
                    System.Func<int> size = name.Size;
                    foreach (object item in _values) { }
                }

                [FramePath]
                IEnumerable<int> Values()
                {
                    yield return _hp;
                }

                static void Log(string text, params int[] values) { }

                static void Gather(params List<int> values) { }
            }

            static class Words
            {
                public static int Size(this string text) => text.Length;
            }
            """;

        await Assert
            .That(await Direct(source))
            .IsEquivalentTo([
                ("TRA0008", Harness.LineOf(source, "_values.Any()")),
                ("TRA0009", Harness.LineOf(source, "foreach (var value")),
                ("TRA0010", Harness.LineOf(source, "Log(\"hp\"")),
                ("TRA0011", Harness.LineOf(source, "name + name")),
                ("TRA0011", Harness.LineOf(source, "string.Create")),
                ("TRA0012", Harness.LineOf(source, "() => _hp++")),
                ("TRA0013", Harness.LineOf(source, "object boxed")),
                ("TRA0013", Harness.LineOf(source, "_shrink.Equals(_shrink)")),
                ("TRA0012", Harness.LineOf(source, "() => Hit()")),
                ("TRA0013", Harness.LineOf(source, "IComparable held")),
                ("TRA0013", Harness.LineOf(source, "IComparable { }")),
                ("TRA0010", Harness.LineOf(source, "Gather(1, 2)")),
                ("TRA0012", Harness.LineOf(source, "= name.Size;")),
                ("TRA0013", Harness.LineOf(source, "foreach (object item")),
                ("TRA0009", Harness.LineOf(source, "yield return")),
            ]);
    }

    [Test]
    public async Task What_a_throw_builds_is_not_held_to_the_bans_though_the_branch_beside_it_is()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using Tralys.Analyzers;

            class Hud
            {
                int _hp;
                List<int> _values = new();

                [FramePath]
                int Frame(int slot)
                {
                    if (slot < 0)
                        throw new ArgumentOutOfRangeException(nameof(slot), $"slot {slot} of {_values.Where(v => v > _hp).Count()}");
                    return slot < _values.Count ? _values.Count(v => v > slot) : throw new InvalidOperationException("past " + _hp);
                }
            }
            """;

        await Assert
            .That(await Direct(source))
            .IsEquivalentTo([
                ("TRA0008", Harness.LineOf(source, "return slot <")),
                ("TRA0012", Harness.LineOf(source, "return slot <")),
            ]);
    }

    [Test]
    public async Task An_attributes_arguments_are_off_the_frame_path_though_its_member_is_on()
    {
        const string source = """
            using Tralys.Analyzers;

            [System.AttributeUsage(System.AttributeTargets.All)]
            class TunedAttribute : System.Attribute
            {
                public TunedAttribute(object value, params int[] steps) { }
            }

            [Tuned(0, 1, 2)]
            [FramePath]
            class Panel
            {
                [Tuned(0)]
                int Level { get; set; }

                [Tuned(0)]
                void Frame(int value)
                {
                    object boxed = value;
                }
            }
            """;

        await Assert
            .That(await Direct(source))
            .IsEquivalentTo([("TRA0013", Harness.LineOf(source, "object boxed"))]);
    }

    [Test]
    public async Task Overrides_and_implementations_of_a_frame_path_member_are_on_the_frame_path()
    {
        const string source = """
            using System.Linq;
            using Tralys.Analyzers;

            interface IScene
            {
                [FramePath]
                int Frame();

                [FramePath]
                int Count { get; }
            }

            abstract class Element
            {
                [FramePath]
                protected virtual int Measure() => 0;

                protected virtual int Load() => 0;
            }

            class Panel : Element
            {
                int[] _items = new int[4];

                protected override int Measure() => _items.Sum();

                protected override int Load() => _items.Sum();
            }

            sealed class Grid : Panel
            {
                int[] _cells = new int[4];

                protected override int Measure() => _cells.Max();
            }

            sealed class Scene : IScene
            {
                int[] _items = new int[4];

                public int Frame() => _items.Min();

                int IScene.Count => _items.Count();
            }
            """;

        await Assert
            .That(await Direct(source))
            .IsEquivalentTo([
                ("TRA0008", Harness.LineOf(source, "Measure() => _items.Sum()")),
                ("TRA0008", Harness.LineOf(source, "_cells.Max()")),
                ("TRA0008", Harness.LineOf(source, "_items.Min()")),
                ("TRA0008", Harness.LineOf(source, "_items.Count()")),
            ]);
    }

    [Test]
    public async Task A_member_carrying_an_attribute_whose_class_is_marked_is_a_frame_path()
    {
        var library = Harness.ReferenceGenerated(
            "Library",
            new AttributeSource(),
            """
            using Tralys.Analyzers;

            [FramePath]
            [System.AttributeUsage(System.AttributeTargets.Method)]
            public sealed class QueryAttribute : System.Attribute;
            """
        );
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using Tralys.Analyzers;

            [FramePath]
            [AttributeUsage(AttributeTargets.Method)]
            sealed class StepAttribute : Attribute
            {
                public StepAttribute(string name) => Name = name + "!";

                public string Name { get; }
            }

            [AttributeUsage(AttributeTargets.Method)]
            sealed class SetupAttribute : Attribute;

            sealed class Walker
            {
                readonly IEnumerable<int> _values = new List<int>();

                [Query]
                void Walk() => _ = _values.Sum();

                [Step("a")]
                void Run() => _ = _values.Max();

                [Setup]
                void Load() => _ = _values.Min();
            }
            """;

        await Assert
            .That(await Direct(source, library))
            .IsEquivalentTo([
                ("TRA0008", Harness.LineOf(source, "_values.Sum()")),
                ("TRA0008", Harness.LineOf(source, "_values.Max()")),
            ]);
    }

    [Test]
    public async Task A_cold_root_is_exempt_and_stops_the_reach_through_it()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Linq;
            using Tralys.Analyzers;

            static class Data
            {
                public static readonly IEnumerable<int> Values = new List<int>();
            }

            abstract class SystemBase
            {
                [FramePath]
                protected abstract void OnRun();
            }

            sealed class Startup : SystemBase
            {
                [ColdPath]
                protected override void OnRun()
                {
                    _ = Data.Values.Sum();
                    Load();
                }

                static void Load() => _ = Data.Values.Max();
            }

            sealed class Tick : SystemBase
            {
                protected override void OnRun() => Step();

                static void Step() => _ = Data.Values.Min();
            }
            """;

        await Assert.That(await Direct(source)).IsEmpty();
        await Assert
            .That(await Reached(source))
            .IsEquivalentTo([("TRA0008", Harness.LineOf(source, "Data.Values.Min()"))]);
    }

    [Test]
    public async Task A_virtual_call_reaches_the_overrides_its_receiver_can_be()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Linq;
            using Tralys.Analyzers;

            static class Data
            {
                public static readonly IEnumerable<int> Values = new List<int>();
            }

            abstract class SystemBase
            {
                [FramePath]
                protected abstract void OnRun();
            }

            abstract class Consumer : SystemBase
            {
                public Sink Sink = new();

                protected sealed override void OnRun()
                {
                    OnEvent();
                    Sink.Drain();
                }

                protected abstract void OnEvent();
            }

            sealed class Kills : Consumer
            {
                protected override void OnEvent() => _ = Data.Values.Max();
            }

            class Sink
            {
                public virtual void Drain() { }
            }

            sealed class LoudSink : Sink
            {
                public override void Drain() => _ = Data.Values.Sum();
            }

            abstract class Element
            {
                public virtual int Measure() => 0;
            }

            abstract class Panel : Element
            {
                [FramePath]
                public int Frame() => Measure();
            }

            sealed class Grid : Panel
            {
                public override int Measure() => Data.Values.Min();
            }

            sealed class Label : Element
            {
                public override int Measure() => Data.Values.First();
            }
            """;

        await Assert
            .That(await Reached(source))
            .IsEquivalentTo([
                ("TRA0008", Harness.LineOf(source, "Data.Values.Max()")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.Sum()")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.Min()")),
            ]);
    }

    [Test]
    public async Task An_interface_call_reaches_the_implementations_its_receiver_can_be()
    {
        const string source = """
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using System.Linq;
            using Tralys.Analyzers;

            static class Data
            {
                public static readonly IEnumerable<int> Values = new List<int>();
            }

            interface IRule
            {
                bool Allow(int at);

                int Cost { get; }
            }

            sealed class Gate : IRule
            {
                public bool Allow(int at) => Data.Values.Any();

                public int Cost => Data.Values.Sum();
            }

            abstract class Pool : IRule
            {
                public abstract bool Allow(int at);

                int IRule.Cost => 0;
            }

            sealed class Deep : Pool
            {
                public override bool Allow(int at) => Data.Values.Max() > at;
            }

            interface IRow<T>
            {
                void Fill(T value);

                static abstract int Width();
            }

            sealed class Count : IRow<int>
            {
                public void Fill(int value) => _ = Data.Values.Min();

                public static int Width() => Data.Values.Count();
            }

            sealed class Name : IRow<string>
            {
                public void Fill(string value) => _ = Data.Values.First();

                public static int Width() => Data.Values.Last();
            }

            interface ILease : IDisposable;

            sealed class Lease : ILease
            {
                public void Dispose() => _ = Data.Values.Average();
            }

            struct Walk : IDisposable
            {
                public int Current => 0;

                public bool MoveNext() => false;

                public void Dispose() => _ = Data.Values.LongCount();
            }

            readonly struct Steps
            {
                public Walk GetEnumerator() => default;
            }

            sealed class Bag : IEnumerable<int>
            {
                public IEnumerator<int> GetEnumerator() => Data.Values.Reverse().GetEnumerator();

                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }

            sealed class View
            {
                IRule _rule = new Gate();
                IRow<int> _row = new Count();
                ILease _lease = new Lease();
                int[] _slots = new int[4];

                [FramePath]
                void Frame()
                {
                    _ = _rule.Allow(_rule.Cost);
                    _row.Fill(1);
                    _ = Width<Count>();
                    using (_lease) { }
                    foreach (var step in new Steps()) { }
                    foreach (var slot in _slots) { }
                }

                static int Width<T>() where T : IRow<int> => T.Width();
            }
            """;

        await Assert
            .That(await Reached(source))
            .IsEquivalentTo([
                ("TRA0008", Harness.LineOf(source, "Data.Values.Any()")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.Sum()")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.Max()")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.Min()")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.Count()")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.Average()")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.LongCount()")),
            ]);
    }

    [Test]
    public async Task A_cold_implementation_or_member_stops_the_reach_through_a_call_on_it()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Linq;
            using Tralys.Analyzers;

            static class Data
            {
                public static readonly IEnumerable<int> Values = new List<int>();
            }

            interface IScript
            {
                void Step();

                [ColdPath]
                void Load();
            }

            sealed class Boss : IScript
            {
                public void Step() => Fight();

                public void Load() => _ = Data.Values.Sum();

                static void Fight() => _ = Data.Values.Min();
            }

            sealed class Intro : IScript
            {
                [ColdPath]
                public void Step() => Speak();

                public void Load() { }

                static void Speak() => _ = Data.Values.Max();
            }

            sealed class Runner
            {
                IScript _script = new Boss();

                [FramePath]
                void Frame()
                {
                    _script.Step();
                    _script.Load();
                }
            }
            """;

        await Assert
            .That(await Reached(source))
            .IsEquivalentTo([("TRA0008", Harness.LineOf(source, "Data.Values.Min()"))]);
    }

    [Test]
    public async Task What_a_frame_path_member_calls_is_held_to_its_bans_naming_the_member_that_reaches_it()
    {
        const string source = """
            using System.Linq;
            using Tralys.Analyzers;

            sealed class Shop
            {
                readonly int[] _prices = new int[4];
                readonly int[] _stock = new int[4];
                string _name = "";

                public ref int this[int at]
                {
                    get
                    {
                        _ = _prices.Average();
                        return ref _stock[at];
                    }
                }

                public Shop(string name) => _name = name + "!";

                public int Total => _prices.Sum();

                public string Name
                {
                    get => _name;
                    set => _name = value + "?";
                }

                public string Label(string unit) => Format(unit);

                static string Format(string unit) => unit + "s";

                public int Unused() => _prices.Max();
            }

            sealed class View
            {
                [FramePath]
                void Frame(Shop shop)
                {
                    var made = new Shop("a");
                    var total = shop.Total;
                    var name = shop.Name;
                    var label = shop.Label(name);
                    shop[0] = 1;
                }
            }
            """;

        var reported = await Harness.ReportGenerated(
            new FramePathReachAnalyzer(),
            new AttributeSource(),
            source
        );

        await Assert
            .That(reported.Select(d => (d.Id, d.Location.GetLineSpan().StartLinePosition.Line)))
            .IsEquivalentTo([
                ("TRA0011", Harness.LineOf(source, "name + \"!\"")),
                ("TRA0008", Harness.LineOf(source, "_prices.Sum()")),
                ("TRA0011", Harness.LineOf(source, "unit + \"s\"")),
                ("TRA0008", Harness.LineOf(source, "_prices.Average()")),
            ]);
        await Assert.That(reported.All(d => d.GetMessage().Contains("View.Frame"))).IsTrue();
    }

    [Test]
    public async Task A_frame_path_reaches_an_extension_block_member_by_either_call_form_and_stops_at_a_cold_one()
    {
        const string source = """
            using System.Linq;
            using Tralys.Analyzers;

            sealed class Ui;

            static class Extending
            {
                static readonly int[] Prices = new int[4];

                extension(Ui ui)
                {
                    public int Total() => Prices.Sum();

                    public int Tally() => Prices.Count();

                    [ColdPath]
                    public string Label => "$" + Prices.Length;
                }
            }

            static class View
            {
                [FramePath]
                static int Frame(Ui ui) => ui.Total() + Extending.Tally(ui) + ui.Label.Length;
            }
            """;

        await Assert
            .That(await Reached(source))
            .IsEquivalentTo([
                ("TRA0008", Harness.LineOf(source, "Prices.Sum()")),
                ("TRA0008", Harness.LineOf(source, "Prices.Count()")),
            ]);
    }

    [Test]
    public async Task What_a_frame_path_member_reaches_through_an_index_a_deconstruction_a_pattern_a_with_or_a_collection_expression_is_held_to_its_bans()
    {
        const string source = """
            using System.Collections;
            using System.Collections.Generic;
            using System.Linq;
            using Tralys.Analyzers;

            static class Data
            {
                public static readonly int[] Values = new int[4];
            }

            sealed class Row
            {
                public int Length => Data.Values.Count();

                public int this[int at] => Data.Values.Max();

                public Row Slice(int start, int length) => Data.Values.Any() ? this : this;
            }

            sealed class Pair
            {
                public void Deconstruct(out int a, out int b) => (a, b) = (Data.Values.Sum(), 0);
            }

            sealed class Spot
            {
                public void Deconstruct(out int x, out int y) => (x, y) = (Data.Values.Min(), 0);
            }

            readonly struct Cell
            {
                public void Deconstruct(out int k, out int v) => (k, v) = (Data.Values.First(), 0);
            }

            record Tag
            {
                public string Name { get; init; } = "";

                public Tag() { }

                protected Tag(Tag other) => Name = other.Name + "!";
            }

            sealed class Bag : IEnumerable<int>
            {
                public Bag() => _ = Data.Values.Last();

                public void Add(int value) { }

                public IEnumerator<int> GetEnumerator() => throw new System.NotSupportedException();

                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }

            sealed class View
            {
                [FramePath]
                void Frame(Row row, Pair pair, Spot spot, Cell[] cells, Tag tag)
                {
                    var last = row[^1];
                    var rest = row[1..];
                    var (a, b) = pair;
                    var at = spot is (1, 0);
                    foreach (var (k, v) in cells) { }
                    var renamed = tag with { };
                    Bag bag = [1, 2];
                }
            }
            """;

        await Assert
            .That(await Reached(source))
            .IsEquivalentTo([
                ("TRA0008", Harness.LineOf(source, "Data.Values.Count()")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.Max()")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.Any()")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.Sum()")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.Min()")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.First()")),
                ("TRA0011", Harness.LineOf(source, "other.Name + \"!\"")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.Last()")),
            ]);
    }

    [Test]
    public async Task What_a_frame_path_member_only_hands_on_as_a_delegate_or_handler_is_not_held_to_its_bans()
    {
        const string source = """
            using System;
            using System.Linq;
            using Tralys.Analyzers;

            sealed class View
            {
                static readonly int[] Prices = new int[4];
                static event Action? Changed;
                Func<int>? _later;

                [FramePath]
                void Frame()
                {
                    Changed += OnChanged;
                    _later = Later;
                    Func<int> total = static () => Total();
                    Run(static () => Total());
                    int Local() => Total();
                    _later = Local;
                }

                static void OnChanged() => Prices.Sum();

                static int Later() => Prices.Max();

                static int Total() => Prices.Min();

                static void Run(Func<int> run) { }
            }
            """;

        await Assert.That(await Reached(source)).IsEmpty();
    }

    [Test]
    public async Task A_lambda_carrying_the_frame_path_is_checked_wherever_it_is_written()
    {
        const string source = """
            using System;
            using Tralys.Analyzers;

            [FramePath]
            delegate string Format(string text);

            static class Rows
            {
                static readonly Format Row = static text => text + "!";
                static readonly Func<string, string> Shout = static text => text + "!";

                static void Shape([FramePath] Func<string, string> shape) { }

                static void Wire(bool loud, Func<string, string>? given, int mode)
                {
                    Shape(loud ? (static text => text + "?") : (static text => text));
                    Shape(given ?? (static text => text + "#"));
                    Shape(mode switch { 0 => static text => text + "%", _ => static text => text });
                }
            }
            """;

        await Assert
            .That(await Direct(source))
            .IsEquivalentTo([
                ("TRA0011", Harness.LineOf(source, "Format Row")),
                ("TRA0011", Harness.LineOf(source, "text + \"?\"")),
                ("TRA0011", Harness.LineOf(source, "text + \"#\"")),
                ("TRA0011", Harness.LineOf(source, "text + \"%\"")),
            ]);
    }

    [Test]
    public async Task A_method_group_carrying_the_frame_path_holds_the_method_it_names_and_the_overrides_this_can_be()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using Tralys.Analyzers;

            [FramePath]
            delegate void Handler(int fact);

            static class Data
            {
                public static readonly IEnumerable<int> Values = new List<int>();
            }

            abstract class Reaction
            {
                readonly Handler _handler;

                protected Reaction()
                {
                    _handler = Count;
                    Then(Tick);
                    Then(Drain);
                    Then(Warm);
                }

                static void Then([FramePath] Action drain) { }

                void Count(int fact) => _ = Data.Values.Sum();

                void Tick() => _ = Data.Values.Count();

                protected abstract void Drain();

                [ColdPath]
                void Warm() => _ = Data.Values.Max();
            }

            sealed class Kills : Reaction
            {
                protected override void Drain() => Step();

                static void Step() => _ = Data.Values.Min();
            }
            """;

        await Assert
            .That(await Reached(source))
            .IsEquivalentTo([
                ("TRA0008", Harness.LineOf(source, "Data.Values.Sum()")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.Count()")),
                ("TRA0008", Harness.LineOf(source, "Data.Values.Min()")),
            ]);
    }

    [Test]
    public async Task A_local_function_marked_for_the_frame_path_is_one_wherever_it_is_written()
    {
        const string source = """
            using System.Linq;
            using Tralys.Analyzers;

            static class Startup
            {
                static readonly int[] Prices = new int[4];

                static void Main()
                {
                    var hits = 0;

                    [FramePath]
                    int Frame(int value)
                    {
                        object boxed = value;
                        System.Action bump = () => hits++;
                        return Total();
                    }

                    int Setup() => Prices.Max();

                    Frame(Setup());
                }

                static int Total() => Prices.Sum();
            }
            """;

        await Assert
            .That(await Direct(source))
            .IsEquivalentTo([
                ("TRA0013", Harness.LineOf(source, "object boxed")),
                ("TRA0012", Harness.LineOf(source, "() => hits++")),
            ]);
        await Assert
            .That(await Reached(source))
            .IsEquivalentTo([("TRA0008", Harness.LineOf(source, "Prices.Sum()"))]);
    }

    [Test]
    public async Task A_value_calling_what_enum_value_type_or_object_declares_is_boxed_save_for_HasFlag()
    {
        const string source = """
            using Tralys.Analyzers;

            [System.Flags]
            enum Mood { Calm = 1, Loud = 2 }

            struct Plain { public int X; }

            struct Spelled
            {
                public override string ToString() => "s";
            }

            sealed class View
            {
                Mood _mood;
                Plain _plain;
                Spelled _spelled;

                [FramePath]
                int Frame()
                {
                    var name = _mood.ToString();
                    var hash = _plain.GetHashCode();
                    var kind = _plain.GetType();
                    var own = _spelled.ToString();
                    var number = _plain.X.ToString();
                    var calm = _mood.HasFlag(Mood.Calm);
                    return Label().Length + Named(_mood).Length + Free(_plain).Length + hash;
                }

                string Label() => _mood.ToString();

                static string Named<T>(T value) where T : struct, System.Enum => value.ToString();

                static string Free<T>(T value) where T : struct => value.ToString();
            }
            """;

        await Assert
            .That(await Direct(source))
            .IsEquivalentTo([
                ("TRA0013", Harness.LineOf(source, "var name")),
                ("TRA0013", Harness.LineOf(source, "var hash")),
                ("TRA0013", Harness.LineOf(source, "var kind")),
            ]);
        await Assert
            .That(await Reached(source))
            .IsEquivalentTo([
                ("TRA0013", Harness.LineOf(source, "string Label()")),
                ("TRA0013", Harness.LineOf(source, "string Named<T>")),
            ]);
    }
}
