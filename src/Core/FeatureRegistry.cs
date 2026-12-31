using System.Reflection;

namespace ShourZnotch.Core;

/// Finds every feature by reflection, starts and stops them, and keeps one failing feature from hurting the rest.
sealed class FeatureRegistry
{
    public sealed class Entry
    {
        public required IslandFeature Feature;
        public bool Running;
        public bool Failed;
        public List<PanelPage> Pages = new();
    }

    readonly FeatureContext _context;
    readonly GeneralSettings _general;
    readonly List<Entry> _entries = new();

    public FeatureRegistry(FeatureContext context, GeneralSettings general)
    {
        _context = context;
        _general = general;
    }

    public IReadOnlyList<Entry> Entries => _entries;
    public event Action? PagesChanged;

    public static IEnumerable<Type> FeatureTypes()
    {
        Type[] types;
        try { types = Assembly.GetExecutingAssembly().GetTypes(); }
        catch (ReflectionTypeLoadException ex) { types = ex.Types.OfType<Type>().ToArray(); }
        return types.Where(t => !t.IsAbstract && typeof(IslandFeature).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null)
                    .OrderBy(t => t.FullName, StringComparer.Ordinal);
    }

    public void Discover()
    {
        foreach (var type in FeatureTypes())
            Log.Try($"create feature {type.Name}", () => _entries.Add(new Entry { Feature = (IslandFeature)Activator.CreateInstance(type)! }));
        var sorted = _entries.OrderBy(e => e.Feature.Order).ThenBy(e => e.Feature.Id, StringComparer.Ordinal).ToList();
        _entries.Clear(); _entries.AddRange(sorted);
    }

    public bool IsEnabled(IslandFeature feature) =>
        feature.EnabledByDefault ? !_general.DisabledFeatures.Contains(feature.Id) : _general.EnabledFeatures.Contains(feature.Id);

    public void StartEnabled()
    {
        foreach (var e in _entries)
            if (IsEnabled(e.Feature)) Start(e);
        PagesChanged?.Invoke();
    }

    public void SetEnabled(Entry entry, bool enabled)
    {
        var id = entry.Feature.Id;
        _general.DisabledFeatures.Remove(id);
        _general.EnabledFeatures.Remove(id);
        if (enabled != entry.Feature.EnabledByDefault) (enabled ? _general.EnabledFeatures : _general.DisabledFeatures).Add(id);
        _context.Settings.Save(GeneralSettings.Section);
        if (enabled && !entry.Running) Start(entry);
        else if (!enabled && entry.Running) Stop(entry);
        PagesChanged?.Invoke();
    }

    void Start(Entry e)
    {
        e.Failed = !Log.Try($"start {e.Feature.Id}", () => e.Feature.Start(_context));
        // Stop is still called for a half started feature so that it can clean up
        e.Running = true;
        if (e.Failed) { Stop(e); e.Failed = true; return; }
        e.Failed = !Log.Try($"pages {e.Feature.Id}", () => e.Pages = e.Feature.GetPages().ToList());
    }

    void Stop(Entry e)
    {
        Log.Try($"stop {e.Feature.Id}", e.Feature.Stop);
        e.Running = false;
        e.Failed = false;
        e.Pages.Clear();
    }

    public void StopAll()
    {
        foreach (var e in _entries)
            if (e.Running) Stop(e);
    }

    /// Pages of all running features, in Order.
    public IReadOnlyList<PanelPage> Pages => _entries.SelectMany(e => e.Pages).OrderBy(p => p.Order).ThenBy(p => p.Id, StringComparer.Ordinal).ToList();
}
