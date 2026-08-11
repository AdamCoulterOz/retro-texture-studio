namespace TextureStudio.Core.Games;

/// <summary>How a copy of the game got onto this machine. Which one it is decides where to look
/// for it, and a person always knows the answer even when they have no idea what a path is.</summary>
public enum GameStore
{
    Unknown = 0,
    Steam,
    Gog,
    Manual,
}

/// <summary>The desktop the browser is running on. Only three matter here, and only because
/// each store puts its games somewhere different on each.</summary>
public enum HostOs
{
    Unknown = 0,
    Windows,
    MacOs,
    Linux,
}

/// <summary>Where to send someone with a granted-folder picker.
///
/// This is the half of bstone's launcher detection a browser can keep. The other half — reading
/// the Windows registry, Steam's <c>libraryfolders.vdf</c> and GOG's Galaxy SQLite database to
/// find installs without asking — needs ambient filesystem access, which a page does not have.
/// So the paths bstone would have looked in become the paths we tell the user to grant.</summary>
/// <param name="Folder">The folder to grant, written the way the OS shows it.</param>
/// <param name="Note">Anything else worth knowing before the picker opens.</param>
public sealed record StoreGuidance(string Folder, string Note);

/// <summary>Where to buy it, for someone who does not own it yet.</summary>
/// <param name="Store">Which storefront.</param>
/// <param name="Label">Its name, for the link.</param>
/// <param name="Url">Product page. Ids are bstone's, from its Steam manifest and GOG Galaxy
/// lookups, so they are the same ones the engine uses to find an install.</param>
public sealed record GamePurchaseLink(GameStore Store, string Label, string Url);
