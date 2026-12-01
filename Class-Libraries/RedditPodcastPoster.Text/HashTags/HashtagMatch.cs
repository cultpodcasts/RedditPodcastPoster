namespace RedditPodcastPoster.Text.HashTags;

/// <summary>
/// One hashtag found in text: body (source casing) plus UTF-16 indices for the leading hash and
/// the trimmed body end (exclusive). Bluesky uses these to compute facet UTF-8 byte offsets.
/// </summary>
internal readonly record struct HashtagMatch(string Tag, int HashCharIndex, int TrimmedEndCharIndex);
