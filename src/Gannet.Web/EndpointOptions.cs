namespace Gannet.Web;

/// <summary>Gannet:Endpoints - each front end can be switched off on its own.</summary>
public sealed class EndpointOptions
{
    public bool Ui { get; set; } = true;
    public bool Api { get; set; } = true;
    public bool Mcp { get; set; } = true;
}
