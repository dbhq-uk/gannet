using Gannet.Core.Services;

namespace Gannet.TestSupport;

public sealed class FakeServiceCatalog(ISearchProvider search, IPageReader reader) : IServiceCatalog
{
    public IReadOnlyList<ServiceDescriptor> SearchServices => [new(search.Name, search.Type, search.DisplayName, search.Terms, search.ReturnsPageContent)];

    public IReadOnlyList<ServiceDescriptor> Readers => [new(reader.Name, reader.Type, reader.DisplayName, reader.Terms, true)];

    public IReadOnlyList<ModelDescriptor> Models => [new("scripted", "Fake", "scripted")];

    public ISearchProvider GetSearch(string name) => name == search.Name ? search : throw new UnknownServiceException("search service", name, [search.Name]);

    public IPageReader GetReader(string name) => name == reader.Name ? reader : throw new UnknownServiceException("reader", name, [reader.Name]);

    public Task<ServiceCheckResult> CheckAsync(string kind, string name, CancellationToken ct) => Task.FromResult(new ServiceCheckResult(true, "ok"));
}
