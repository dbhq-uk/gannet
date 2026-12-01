# Security

Report a vulnerability privately through GitHub's "Report a vulnerability" button on the Security tab of this repository. Please do not open a public issue.

Gannet holds API keys for model and search services. Run it on localhost, or behind one of its sign-in modes (`ApiKey`, `Oidc`, `CloudflareAccess`). In its default `None` mode it refuses to listen on anything but the loopback address, and it also refuses requests that carry a proxy header, name a host other than localhost, or are a cross-site write.

The API, MCP and `gannet --server` sign in with API keys in every mode. With `Oidc` and no key under `Gannet:Auth:ApiKeys`, browsers can sign in but those three have no way in, and gannet logs a warning at start. Make a key with `gannet keys new <name>`. Behind a proxy that ends TLS, set `Gannet:PublicUrl` to the `https://` address so cookies are marked Secure and the `Oidc` redirect address is right.

Supported versions: the latest commit on `main`.
