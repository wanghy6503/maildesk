using MailDesk.Core.Mail;

namespace MailDesk.Core.Tests.Mail;

public sealed class ReferenceSampleTests
{
    [Fact]
    public void Sample_is_own_id_then_last_in_reply_to_then_first_reference_then_the_last_97_references()
    {
        ReferenceSample sample = ReferenceSample.Create("<own@x>", ["<old@x>", "<parent@x>"], ["<root@x>", "<a@x>", "<b@x>"]);

        Assert.Equal(["own@x", "parent@x", "root@x", "a@x", "b@x"], sample.Values);
    }

    [Fact]
    public void Lookup_order_is_in_reply_to_then_references_from_last_to_first_then_own_id()
    {
        ReferenceSample sample = ReferenceSample.Create("<own@x>", ["<parent@x>"], ["<root@x>", "<a@x>", "<b@x>"]);

        Assert.Equal(["parent@x", "b@x", "a@x", "root@x", "own@x"], sample.LookupOrder);
    }

    [Fact]
    public void More_than_100_references_keep_the_first_and_the_last_97()
    {
        string[] references = [.. Enumerable.Range(0, 150).Select(i => $"<r{i}@x>")];

        ReferenceSample sample = ReferenceSample.Create("<own@x>", ["<parent@x>"], references);

        Assert.Equal(100, sample.Values.Count);
        Assert.Equal(["own@x", "parent@x", "r0@x"], sample.Values.Take(3));
        Assert.Equal(Enumerable.Range(53, 97).Select(i => $"r{i}@x"), sample.Values.Skip(3));
        Assert.DoesNotContain("r1@x", sample.Values);
        Assert.DoesNotContain("r52@x", sample.Values);
        Assert.Equal("parent@x", sample.LookupOrder[0]);
        Assert.Equal("r149@x", sample.LookupOrder[1]);
        Assert.Equal("r0@x", sample.LookupOrder[^2]);
        Assert.Equal("own@x", sample.LookupOrder[^1]);
    }

    [Fact]
    public void Exactly_97_references_are_all_kept()
    {
        string[] references = [.. Enumerable.Range(0, 97).Select(i => $"r{i}@x")];

        ReferenceSample sample = ReferenceSample.Create(null, [], references);

        Assert.Equal(references, sample.Values);
    }

    [Fact]
    public void Duplicates_empty_values_and_values_longer_than_998_characters_are_dropped()
    {
        string tooLong = new('x', 999);
        string longest = new('y', 998);

        ReferenceSample sample = ReferenceSample.Create("<a@x>", ["  "], ["<a@x>", "a@x", "<>", tooLong, longest, "<b@x>", "b@x"]);

        Assert.Equal(["a@x", longest, "b@x"], sample.Values);
        Assert.Equal(["b@x", longest, "a@x"], sample.LookupOrder);
    }

    [Fact]
    public void Values_are_compared_case_sensitively()
    {
        ReferenceSample sample = ReferenceSample.Create("<A@x>", ["<a@x>"], []);

        Assert.Equal(["A@x", "a@x"], sample.Values);
    }

    [Fact]
    public void A_message_without_any_reference_header_samples_only_its_own_id()
    {
        Assert.Equal(["own@x"], ReferenceSample.Create(" <own@x> ", [], []).Values);
        Assert.Empty(ReferenceSample.Create(null, [], []).Values);
        Assert.Empty(ReferenceSample.Create(null, [], []).LookupOrder);
    }
}
