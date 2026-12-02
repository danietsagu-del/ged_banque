using ged_banque.Security;
using Xunit;

namespace ged_banque.Tests;

/// <summary>The two pure rules behind the read journal and the preview stream, on their whole domain.</summary>
public sealed class ReadAuditRulesTests
{
    // A follow-up is exactly one byte range after byte 0 with no If-Range; every form the server answers with the whole file
    // (malformed, several ranges or headers, another unit, an If-Range) starts a read, so it can never hide behind an earlier line.
    [Theory]
    [InlineData(null, null, true)]
    [InlineData("", null, true)]
    [InlineData("bytes=0-", null, true)]
    [InlineData("bytes=0-99", null, true)]
    [InlineData("bytes=00-", null, true)]
    [InlineData("BYTES=0-", null, true)]
    [InlineData("bytes=-500", null, true)] // a suffix (the last 500 bytes)
    [InlineData("bytes=0-0, 5-9", null, true)]
    [InlineData("bytes=5-9,0-3", null, true)] // several ranges: answered with the whole file
    [InlineData("bytes=5-,bytes=7-", null, true)] // two Range headers, as the request joins them
    [InlineData("bytes=abc", null, true)]
    [InlineData("items=1-", null, true)]
    [InlineData("bytes=1-", "\"etag\"", true)] // If-Range: the whole file when it does not match
    [InlineData("bytes=1-", null, false)]
    [InlineData("bytes=1-100", null, false)]
    [InlineData("Bytes=1-", null, false)]
    [InlineData("bytes=4096-8191", null, false)]
    public void A_follow_up_is_one_byte_range_after_byte_0_without_if_range(string? range, string? ifRange, bool startsANewRead) =>
        Assert.Equal(startsANewRead, ReadAudit.StartsANewRead(range, ifRange));

    [Fact]
    public void The_window_is_thirty_minutes() => Assert.Equal(TimeSpan.FromMinutes(30), ReadAudit.Window);

    [Theory]
    [InlineData("application/pdf", true)]
    [InlineData("image/png", true)]
    [InlineData("image/jpeg", true)]
    [InlineData("image/gif", true)]
    [InlineData("application/pdfx", false)]
    [InlineData("application/msword", false)]
    [InlineData("application/vnd.openxmlformats-officedocument.wordprocessingml.document", false)]
    [InlineData("video/mp4", false)]
    [InlineData("audio/mpeg", false)]
    [InlineData("application/octet-stream", false)]
    [InlineData("text/html", false)]
    [InlineData("Image/png", false)]
    public void Only_pdf_and_images_are_displayed(string contentType, bool displayable) =>
        Assert.Equal(displayable, ServedFile.IsDisplayable(contentType));
}
