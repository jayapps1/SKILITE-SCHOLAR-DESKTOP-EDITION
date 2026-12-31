namespace SkiliteScholar.Desktop.Services;

/// <summary>Shares only stable selection identities between Writer and Studio. Lookups require
/// the same researcher and workspace; no manuscript or visual content is cached here.</summary>
public sealed class VisualSectionSelection
{
    private Guid? _owner, _workspace, _section;
    public void Set(Guid? owner, Guid workspace, Guid section) { _owner = owner; _workspace = workspace; _section = section; }
    public Guid? Get(Guid? owner, Guid workspace) => owner == _owner && workspace == _workspace ? _section : null;
}
