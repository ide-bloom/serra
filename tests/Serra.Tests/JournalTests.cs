using AwesomeAssertions;
using Serra.Policy;
using Xunit;

namespace Serra.Tests;

public sealed class JournalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "serra-journal-" + Guid.NewGuid().ToString("N"));

    /// <summary>An in-memory stand-in for Image File Execution Options.</summary>
    private sealed class FakeStore : IImageSettingsStore
    {
        public Dictionary<string, RegistryKeySnapshot> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);

        public ImageSettingsSnapshot Capture(string image) =>
            Keys.TryGetValue(image, out var key) ? new ImageSettingsSnapshot(image, true, key) : new ImageSettingsSnapshot(image, false, null);

        public void Restore(ImageSettingsSnapshot snapshot)
        {
            Keys.Remove(snapshot.Image);
            if (snapshot.Existed)
            {
                Keys[snapshot.Image] = snapshot.Key!;
            }
        }
    }

    private static RegistryKeySnapshot Key(string mitigationOptions) =>
        new([new RegistryValueSnapshot("MitigationOptions", "Binary", mitigationOptions)], new Dictionary<string, RegistryKeySnapshot>());

    [Fact]
    public void Interrupted_trial_is_restored_on_the_next_start()
    {
        var store = new FakeStore();
        store.Keys["app.exe"] = Key("AAAA");
        var journal = new Journal(_dir);

        // Trial starts: snapshot journaled, then the setting changes, then Serra "crashes".
        var before = store.Capture("app.exe");
        journal.Begin(JournalOperation.ImageTrial, [before]);
        store.Keys["app.exe"] = Key("ACGACG");
        store.Keys["new.exe"] = Key("XX");

        // Next start, in a fresh Journal instance as a new process would have.
        var report = new JournalRecovery(new Journal(_dir), store).Recover();

        report.Recovered.Should().ContainSingle().Which.State.Should().Be(JournalState.Recovered);
        report.Failed.Should().BeEmpty();
        store.Capture("app.exe").Should().BeEquivalentTo(before);
        new Journal(_dir).Pending().Should().BeEmpty();
    }

    [Fact]
    public void Recovery_deletes_settings_for_images_that_had_none()
    {
        var store = new FakeStore();
        var journal = new Journal(_dir);
        journal.Begin(JournalOperation.ImageTrial, [store.Capture("fresh.exe")]);
        store.Keys["fresh.exe"] = Key("ZZ");

        new JournalRecovery(journal, store).Recover();
        store.Keys.Should().NotContainKey("fresh.exe");
    }

    [Fact]
    public void Completed_entries_are_left_alone()
    {
        var store = new FakeStore();
        var journal = new Journal(_dir);
        var entry = journal.Begin(JournalOperation.PolicyApply, [store.Capture("app.exe")]);
        journal.Transition(entry, JournalState.Completed);
        store.Keys["app.exe"] = Key("APPLIED");

        new JournalRecovery(journal, store).Recover().Recovered.Should().BeEmpty();
        store.Keys.Should().ContainKey("app.exe");
    }

    [Fact]
    public void Multi_image_entries_restore_every_image()
    {
        var store = new FakeStore();
        store.Keys["a.exe"] = Key("A");
        var journal = new Journal(_dir);
        journal.Begin(JournalOperation.PolicyApply, [store.Capture("a.exe"), store.Capture("b.exe")]);
        store.Keys["a.exe"] = Key("A2");
        store.Keys["b.exe"] = Key("B2");

        new JournalRecovery(journal, store).Recover();
        store.Keys.Should().ContainSingle().Which.Value.Should().BeEquivalentTo(Key("A"));
    }

    [Fact]
    public void Records_survive_and_round_trip_as_json()
    {
        var journal = new Journal(_dir);
        var entry = journal.Begin(JournalOperation.PolicyRollback, [new ImageSettingsSnapshot("x.exe", true, Key("QQ"))], "backup", "policy.xml", "apply-1", "note");
        var loaded = new Journal(_dir).Get(entry.Id)!;
        loaded.Should().BeEquivalentTo(entry);
        Directory.GetFiles(_dir, "*.tmp").Should().BeEmpty("records are renamed into place atomically");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }
}
