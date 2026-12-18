using SeModPublisher;

namespace SeModPublisher.Tests;

public class ChangeNoteTests
{
    [Fact]
    public void Commit_line_then_subjects() =>
        Assert.Equal("Commit abc123 (dev)\n\n- Two\n- One", Publisher.BuildChangeNote(null, "abc123", "dev", ["Two", "One"]));

    [Fact]
    public void Message_goes_first() =>
        Assert.Equal("Big update\n\nCommit abc123 (main)", Publisher.BuildChangeNote("  Big update \n", "abc123", "main", []));
}
