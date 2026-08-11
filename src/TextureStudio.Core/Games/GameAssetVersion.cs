namespace TextureStudio.Core.Games;

/// <summary>A release of a game's art file that we can recognise byte-for-byte.
///
/// The hashes are bstone's, from the resource tables in <c>id_ca.cpp</c>. Note what they
/// actually distinguish: nine of bstone's versions collapse to five VSWAP hashes, because the
/// art file does not change across most point releases. So this identifies the ART SET, and
/// says so — claiming "v2.1" from a file shared by v2.0, v2.1 and v3.0 would be a precision the
/// bytes do not carry.
///
/// Matching one is a stronger statement than any count check could make: the file is identical
/// to a known good copy, so whatever it decodes to is by definition what that release holds.</summary>
/// <param name="Sha1">Lowercase hex digest of the whole asset file.</param>
/// <param name="Name">What to call this art set on its own, releases and all — for places
/// where nothing else has named the edition.</param>
/// <param name="EditionId">The <see cref="GameEdition"/> this art belongs to.</param>
/// <param name="Release">Just the release part, for use beside an edition name that has already
/// been said. Several releases sharing one art file are all named, slash-separated, rather than
/// given as a range: a range reads as two endpoints and silently drops whatever sits between
/// them.</param>
public sealed record GameAssetVersion(string Sha1, string Name, string EditionId, string Release);

/// <summary>What we can say about the file a workspace imported.</summary>
/// <param name="Version">The release it matched, or null when nothing did.</param>
/// <param name="Sha1">The digest computed, so an unknown file can still be reported and
/// compared against the table by hand.</param>
public sealed record GameAssetIdentity(GameAssetVersion? Version, string Sha1)
{
    public bool IsKnown => Version is not null;
}
