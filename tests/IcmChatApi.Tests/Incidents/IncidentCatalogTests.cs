using IcmChatApi.Incidents;

namespace IcmChatApi.Tests.Incidents;

public sealed class IncidentCatalogTests : IDisposable
{
    private readonly string _tempFile = Path.GetTempFileName();

    public void Dispose() => File.Delete(_tempFile);

    private IncidentCatalog LoadFrom(params string[] lines)
    {
        File.WriteAllLines(_tempFile, lines);
        return new IncidentCatalog(_tempFile);
    }

    [Fact]
    public void Loads_the_shipped_dataset()
    {
        // The real incidents.json is linked into the API's output folder (Data\incidents.json).
        var catalog = new IncidentCatalog(Path.Combine(AppContext.BaseDirectory, "Data", "incidents.json"));

        Assert.Equal(25, catalog.Count);
        Assert.True(catalog.TryGet("incident-03", out var info));
        Assert.Equal("Cache Stampede on Product Detail Endpoint", info.Title);
    }

    [Fact]
    public void Lookup_is_case_insensitive()
    {
        var catalog = LoadFrom("""{"id": "incident-03", "title": "T", "service": "S"}""");

        Assert.True(catalog.TryGet("Incident-03", out _));
    }

    [Fact]
    public void Skips_blank_lines()
    {
        var catalog = LoadFrom("""{"id": "incident-01", "title": "T", "service": "S"}""", "", "   ");

        Assert.Equal(1, catalog.Count);
    }

    [Fact]
    public void Unknown_id_returns_false()
    {
        var catalog = LoadFrom("""{"id": "incident-01", "title": "T", "service": "S"}""");

        Assert.False(catalog.TryGet("incident-99", out _));
    }

    [Theory]
    [InlineData("""{"title": "no id"}""", "has no 'id'")]
    [InlineData("""not json""", "invalid JSON")]
    public void Bad_line_fails_fast_with_line_number(string badLine, string expectedMessage)
    {
        var ex = Assert.Throws<InvalidDataException>(() =>
            LoadFrom("""{"id": "incident-01", "title": "T", "service": "S"}""", badLine));

        Assert.Contains(":2:", ex.Message);
        Assert.Contains(expectedMessage, ex.Message);
    }

    [Fact]
    public void Duplicate_id_fails_fast()
    {
        var line = """{"id": "incident-01", "title": "T", "service": "S"}""";

        var ex = Assert.Throws<InvalidDataException>(() => LoadFrom(line, line));

        Assert.Contains("duplicate incident id 'incident-01'", ex.Message);
    }
}
