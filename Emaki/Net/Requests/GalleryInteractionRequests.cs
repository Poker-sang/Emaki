using System.Text.Json.Serialization;

namespace Emaki.Net.Requests;

internal sealed class RateGalleryRequest(GalleryId id, GalleryApiSession session, int halfStars)
    : GalleryApiRequest("rategallery", id, session)
{
    [JsonPropertyName("rating")]
    public int HalfStars { get; } = halfStars;
}

internal sealed class VoteTagRequest(GalleryId id, GalleryApiSession session, string tag, bool upvote)
    : GalleryApiRequest("taggallery", id, session)
{
    [JsonPropertyName("tags")]
    public string Tag { get; } = tag;

    [JsonPropertyName("vote")]
    public int Vote { get; } = upvote ? 1 : -1;
}

internal sealed class VoteCommentRequest(GalleryId id, GalleryApiSession session, long commentId, bool upvote)
    : GalleryApiRequest("votecomment", id, session)
{
    [JsonPropertyName("comment_id")]
    public long CommentId { get; } = commentId;

    [JsonPropertyName("comment_vote")]
    public int Vote { get; } = upvote ? 1 : -1;
}

internal sealed class SuggestTagsRequest(string text) : ApiRequest("tagsuggest")
{
    [JsonPropertyName("text")]
    public string Text { get; } = text;
}
