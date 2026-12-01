# Choose a sign-in mode

One mode covers the web UI, the API, MCP and the CLI's `--server`. Set it
with `Gannet:Auth:Mode` (see [configuration](configuration.md)).

## None

The default. No sign-in, for one person on one machine.

None mode answers only requests that come from this machine. It refuses:

- a connection from another address;
- a request whose `Host` is not `localhost`, `127.0.0.1` or `[::1]` (this
  stops DNS rebinding);
- a request with a proxy header (`X-Forwarded-For`, `X-Forwarded-Host`,
  `Forwarded`);
- a write whose `Origin` names another site.

If gannet is listening beyond loopback it stops at start. Inside a container
it must listen on all addresses, so `compose.yaml` sets
`Gannet__Auth__AllowUnauthenticatedNetwork` to `true` and publishes the
port on `127.0.0.1` only. Remove that line before you publish the port on
anything wider, and choose another mode.

## ApiKey

Make a key (`gannet` is the command line program; see
[getting started](getting-started.md) for how to run it, or in Compose use
`docker compose exec gannet dotnet /app/cli/gannet.dll keys new alice`):

```
gannet keys new alice
```

It prints the key once, then an entry to add to `Gannet:Auth:ApiKeys`:

```
{ "Name": "alice", "Sha256": "<64 hexadecimal characters>" }
```

Set the mode and the entry, for example as environment variables:

```
Gannet__Auth__Mode=ApiKey
Gannet__Auth__ApiKeys__0__Name=alice
Gannet__Auth__ApiKeys__0__Sha256=<64 hexadecimal characters>
```

Only the hash is stored. People paste the key on the sign-in page. A
sign-in cookie lasts 30 days, but it is checked again on every request, so
removing a key or an admin takes effect at once. The key's name owns the
runs it starts. `local` is reserved for runs started from the command line.

## Oidc

Sign in through an OpenID Connect provider. Set `Authority`, `ClientId` and
`ClientSecret` under `Gannet:Auth:Oidc`. gannet uses the code flow with
PKCE, asks for the `email` and `profile` scopes, and uses the callback path
`/signin-oidc`, so register `https://<host>/signin-oidc` with the provider.
The owner of a run is the `preferred_username` claim, then `email`, then
`sub`. An email the provider marks `email_verified: false` is ignored.

Microsoft Entra ID:

```
Gannet__Auth__Mode=Oidc
Gannet__Auth__Oidc__Authority=https://login.microsoftonline.com/<tenant-id>/v2.0
Gannet__Auth__Oidc__ClientId=<application-id>
Gannet__Auth__Oidc__ClientSecret=<secret>
```

Keycloak:

```
Gannet__Auth__Mode=Oidc
Gannet__Auth__Oidc__Authority=https://keycloak.example.com/realms/<realm>
Gannet__Auth__Oidc__ClientId=gannet
Gannet__Auth__Oidc__ClientSecret=<secret>
```

The API, MCP and `--server` use API keys, not Oidc. With Oidc on and no
`Gannet:Auth:ApiKeys`, gannet logs a warning at start, because those have no
way in. Make a key with `gannet keys new` for them.

## Behind a proxy that ends TLS

Set `Gannet:PublicUrl` to the `https://` address people use. Cookies are then
always Secure, and the Oidc redirect uses that address. Without it, cookies
follow the request, and a proxy makes every request look like http.

## Admins

`Gannet:Auth:Admins` lists owners (emails or key names) who can see every
user's runs. In None mode the one user is an admin.

## From the command line and MCP clients

Give the CLI a running instance with `--server` and the key in
`GANNET_API_KEY`:

```
GANNET_API_KEY=gnt_... gannet research "..." --server https://gannet.example.com
```

An MCP client sends the same key as a bearer token:

```
claude mcp add --transport http gannet https://gannet.example.com/mcp \
  --header "Authorization: Bearer gnt_..."
```
