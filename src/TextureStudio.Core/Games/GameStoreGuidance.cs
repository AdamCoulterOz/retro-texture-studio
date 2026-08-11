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
/// <param name="PickerBlocked">Chrome refuses to grant this folder at all.
///
/// The File System Access API keeps a blocklist of sensitive directories and declines them with
/// "can't open this folder because it contains system files" — no prompt, no way round it. It
/// covers <c>~/Library</c> and everything under it on macOS, and Program Files on Windows, which
/// is exactly where Steam installs by default on both.
///
/// The way through is the file picker rather than the folder picker: <c>&lt;input type="file"&gt;</c>
/// predates that API, is not governed by it, and reads a blocked path perfectly well. So a
/// blocked suggestion is not a dead end, it is an instruction to take the other route.</param>
public sealed record StoreGuidance(string Folder, string Note, bool PickerBlocked = false);

/// <summary>Where to buy it, for someone who does not own it yet.</summary>
/// <param name="Store">Which storefront.</param>
/// <param name="EditionId">The <see cref="GameEdition"/> this buys, so a workspace already
/// pinned to one release is not offered the others.</param>
/// <param name="Url">Product page.
///
/// Steam's is its app id, which doubles as a store URL. GOG's is a slug: its numeric product id
/// identifies an INSTALLATION, which is all bstone reads it for, and putting it in a store URL
/// yields a dead link. The two storefronts look like the same trick and only one of them is.</param>
public sealed record GamePurchaseLink(GameStore Store, string EditionId, string Url);
