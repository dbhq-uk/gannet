using Gannet.Core.Models;
using Gannet.Core.Services;
using Microsoft.Extensions.AI;

namespace Gannet.TestSupport;

public sealed class FakeChatClientFactory(IChatClient client, ModelCapabilities capabilities) : IChatClientFactory
{
    public IReadOnlyList<ModelDescriptor> Models => [new("scripted", "Fake", "scripted")];

    public Task<ModelHandle> GetAsync(string name, CancellationToken ct) =>
        name == "scripted"
            ? Task.FromResult(new ModelHandle("scripted", client, capabilities))
            : throw new UnknownServiceException("model", name, ["scripted"]);
}
