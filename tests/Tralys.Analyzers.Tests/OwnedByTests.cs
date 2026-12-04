namespace Tralys.Analyzers.Tests;

public sealed class OwnedByTests
{
    [Test]
    public async Task An_owned_step_is_reached_only_from_its_owners_or_their_named_members()
    {
        const string source = """
            using Tralys.Analyzers;

            public sealed class Store
            {
                [OwnedBy(typeof(Slot<>))]
                [OwnedBy(typeof(Manager), nameof(Manager.Stamp))]
                public void Write() { }

                [OwnedBy(typeof(Slot<>))]
                public int Policy => 0;
            }

            public static class Slot<T>
            {
                public static int Release(Store store)
                {
                    System.Action later = () => store.Write();
                    later();
                    return store.Policy;
                }
            }

            public sealed class Manager
            {
                public void Stamp(Store store) => store.Write();

                public void Restamp(Store store) => store.Write();
            }

            public static class Outsider
            {
                public static void Write(Store store) => store.Write();

                public static System.Action Defer(Store store) => store.Write;

                public static int Read(Store store) => store.Policy;
            }
            """;

        var reported = await Harness.AnalyzeGenerated(
            new OwnedByAnalyzer(),
            new OwnedByAttributeSource(),
            source
        );

        await Assert
            .That(reported)
            .IsEquivalentTo([
                ("TRA0006", Harness.LineOf(source, "public void Restamp")),
                ("TRA0006", Harness.LineOf(source, "public static void Write")),
                ("TRA0006", Harness.LineOf(source, "System.Action Defer")),
                ("TRA0006", Harness.LineOf(source, "public static int Read")),
            ]);
    }

    [Test]
    public async Task An_owner_name_that_names_overloads_is_rejected()
    {
        const string source = """
            using Tralys.Analyzers;

            public sealed class Store
            {
                [OwnedBy(typeof(Manager), nameof(Manager.Stamp))]
                public void Write() { }
            }

            public sealed class Manager
            {
                public void Stamp() { }

                public void Stamp(int times) { }
            }
            """;

        var reported = await Harness.AnalyzeGenerated(
            new OwnedByAnalyzer(),
            new OwnedByAttributeSource(),
            source
        );

        await Assert
            .That(reported)
            .IsEquivalentTo([("TRA0007", Harness.LineOf(source, "[OwnedBy(typeof(Manager)"))]);
    }

    [Test]
    public async Task An_owned_step_in_a_referenced_assembly_is_refused_to_its_callers()
    {
        var store = Harness.ReferenceGenerated(
            "Store",
            new OwnedByAttributeSource(),
            """
            using Tralys.Analyzers;

            public sealed class Store
            {
                [OwnedBy(typeof(Manager))]
                public void Write() { }

                public void Read() { }
            }

            public sealed class Manager;
            """
        );
        const string source = """
            public static class Outsider
            {
                public static void Write(Store store) => store.Write();

                public static void Read(Store store) => store.Read();
            }
            """;

        var reported = await Harness.AnalyzeGenerated(
            new OwnedByAnalyzer(),
            new OwnedByAttributeSource(),
            source,
            store
        );

        await Assert
            .That(reported)
            .IsEquivalentTo([("TRA0006", Harness.LineOf(source, "public static void Write"))]);
    }
}
