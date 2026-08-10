namespace TextureStudio.App.Services;

/// <summary>One remembered project folder. The handle itself stays in the browser — this is the
/// id needed to ask for it back and the name needed to offer it.</summary>
public sealed record RecentProject(string Id, string Name);
