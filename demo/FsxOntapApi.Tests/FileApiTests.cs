using System.Net;
using System.Net.Http.Headers;
using FsxOntapApi;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace FsxOntapApi.Tests;

public class FileApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;
    private readonly InMemoryFileService _fileService = new();

    public FileApiTests(WebApplicationFactory<Program> factory)
    {
        _client = factory.WithWebHostBuilder(b =>
            b.ConfigureServices(s =>
            {
                s.AddSingleton<IFileService>(_fileService);
            }))
            .CreateClient();
    }

    [Fact]
    public async Task Get_Health_Returns200()
    {
        var response = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Post_ThenGet_ReturnsContent()
    {
        var content = new StringContent("hello world");
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("text/plain");

        await _client.PostAsync("/files/test.txt", content);
        var response = await _client.GetAsync("/files/test.txt");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("\"hello world\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Get_NonExistentFile_Returns404()
    {
        var response = await _client.GetAsync("/files/missing.txt");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task List_ReturnsAllFiles()
    {
        _fileService.Seed("a.txt", "x");
        _fileService.Seed("b.txt", "y");

        var response = await _client.GetAsync("/files");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("a.txt", body);
        Assert.Contains("b.txt", body);
    }

    [Fact]
    public async Task Delete_ExistingFile_Returns204()
    {
        _fileService.Seed("del.txt", "bye");
        var response = await _client.DeleteAsync("/files/del.txt");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Delete_NonExistentFile_Returns404()
    {
        var response = await _client.DeleteAsync("/files/ghost.txt");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}

// In-memory IFileService for tests — no disk I/O
public class InMemoryFileService : IFileService
{
    private readonly Dictionary<string, string> _store = [];

    public void Seed(string name, string content) => _store[name] = content;

    public IEnumerable<string> List() => _store.Keys;
    public Task<string?> ReadAsync(string name) =>
        Task.FromResult(_store.TryGetValue(name, out var v) ? v : null);
    public Task WriteAsync(string name, string content) { _store[name] = content; return Task.CompletedTask; }
    public bool Delete(string name) => _store.Remove(name);
}
