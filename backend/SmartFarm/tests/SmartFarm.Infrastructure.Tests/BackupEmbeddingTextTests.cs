using SmartFarm.Infrastructure.Platform;
using Xunit;

namespace SmartFarm.Infrastructure.Tests;

/// <summary>
/// Máy chưa cài pgvector lưu embedding dạng chữ "[f1,f2,...]" (do AgricultureDocumentService ghi bằng định dạng "R").
/// Sao lưu phải đọc lại đúng giá trị đó; chuỗi hỏng thì bỏ qua để worker tạo lại, không làm hỏng cả bản sao lưu.
/// </summary>
public class BackupEmbeddingTextTests
{
    [Fact]
    public void Parses_the_text_form_written_for_non_pgvector_databases()
    {
        float[] original = [0.1f, -2.5e-7f, 3.4028235E+38f, 0f];
        var text = "[" + string.Join(",", original.Select(v => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture))) + "]";

        Assert.Equal(original, BackupService.ParseEmbeddingText(text));
        Assert.Equal(new[] { 1f, 2f }, BackupService.ParseEmbeddingText(" [1, 2] "));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("[1,abc,3]")]
    public void Empty_or_corrupt_text_yields_no_embedding(string? text) =>
        Assert.Null(BackupService.ParseEmbeddingText(text));
}
