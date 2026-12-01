using System.Text.Json.Serialization;

namespace Emaki.Net.Requests;

internal sealed record AddGalleryCommentRequest([property: JsonPropertyName("commenttext_new")] string Text);

internal sealed record EditGalleryCommentRequest(
    [property: JsonPropertyName("edit_comment")] long CommentId,
    [property: JsonPropertyName("commenttext_edit")] string Text);
