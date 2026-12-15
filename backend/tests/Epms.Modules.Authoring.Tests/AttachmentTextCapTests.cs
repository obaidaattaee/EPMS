using System.Text;
using Epms.Modules.Authoring.Application;

namespace Epms.Modules.Authoring.Tests;

public sealed class AttachmentTextCapTests
{
    [Fact]
    public void Plain_text_attachments_are_capped_like_word_and_pdf()
    {
        var bytes = Encoding.UTF8.GetBytes(new string('a', AttachmentTexts.MaxChars * 3));
        Assert.Equal(AttachmentTexts.MaxChars, AttachmentTexts.PlainText(bytes).Length);
        Assert.Equal("hello", AttachmentTexts.PlainText(Encoding.UTF8.GetBytes("hello")));
    }
}
