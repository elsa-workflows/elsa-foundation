# Protect HTTP endpoints

By default anyone who can reach the server can call the HTTP Endpoint of a published workflow. Two settings of the activity change that:

| Setting | Who may call |
|---|---|
| **Authorize** | Every caller that is signed in. If the host has set its own default authorization policy, the caller must meet that too. |
| **Policy** | Signed-in callers that meet the named authorization policy |

A policy protects the endpoint on its own, also when **Authorize** is off. Both settings are fixed at publish and cannot be expressions.

Elsa uses the authentication schemes and authorization policies of ASP.NET Core. It has no rules of its own.

## Example

This workflow accepts orders from callers that may execute workflows. The policy name `Elsa.Permission:<permission>` asks for an [Elsa permission](https://github.com/elsa-workflows/elsa-foundation/blob/main/docs/reference/authentication-architecture.md) and works on every host with Elsa's identity features, such as the Essentials image:

| HTTP Endpoint setting | Value |
|---|---|
| Path | `orders` |
| Supported methods | `POST` |
| Policy | `Elsa.Permission:workflows/runtime:execute` |

Send an access token with the request:

```bash
curl -X POST https://elsa.example.com/workflows/http/orders \
  -H "Authorization: Bearer $ACCESS_TOKEN" \
  -H "Content-Type: application/json" \
  -d '{ "orderId": 42 }'
```

| Caller | Answer |
|---|---|
| Not signed in, or with an invalid token | `401` |
| Signed in, but not permitted by the policy | `403` |
| Permitted | The answer of the workflow |

A refused request starts nothing, resumes nothing, and its body is not read.

A browser that signs in with a cookie gets the same answers and no redirect to a page. The exception is a host of your own that challenges callers with an external sign-in, such as OpenID Connect: that sends a caller who is not signed in to the identity provider.

Send the token in the `Authorization` header. Elsa leaves that header out of the request that the workflow receives and the run history shows. It does not do that for a token in the query string.

## Policies in the settings of the host

A host such as the Essentials image takes named policies from its settings. Put them in `shells.json`, at the `FoundationIdentityAbstractions` feature:

```json
"FoundationIdentityAbstractions": {
  "AuthorizationPolicies": [
    {
      "Name": "order-clerks",
      "Roles": ["clerk", "manager"],
      "Claims": [{ "Type": "department", "Values": ["sales"] }]
    }
  ]
}
```

Set **Policy** to `order-clerks`. It permits a signed-in caller that has at least one of the roles and all of the claims. A claim matches when it has one of the listed values. Leave out `Roles` or `Claims` when you don't need them.

- **Where roles come from.** `Roles` compares the roles in the token of your identity provider, from its `role` or `roles` claim. The token of a user that Elsa manages itself does not contain role names. Use `Elsa.Permission:<permission>` for those users.
- **Names of claims.** ASP.NET Core renames some claims of an identity provider's token. For example, `scp` becomes `http://schemas.microsoft.com/identity/claims/scope`. Values must be equal, so a claim that holds several scopes in one text matches only that whole text.
- **Mistakes.** The host does not become ready, and serves no endpoint, when a policy has no name, requires nothing, or contains a setting that Elsa does not know or cannot read, such as `"Roles": "clerk"` in place of a list. Its log names the setting.
- **Environment variables.** They replace single entries of a list, not the whole list. An override of `Roles__0` keeps the second role in the file.
- **Clusters.** Give every host of a cluster the same policies.

## Policies in the code of your own host

A host with its own `Program.cs` adds policies as in any ASP.NET Core application:

```csharp
builder.Services.AddAuthorization(options =>
    options.AddPolicy("order-clerks", policy => policy.RequireRole("clerk")));
```

Set **Policy** to `order-clerks`. Register the policy on every host of a cluster. An endpoint always asks for a signed-in caller, also when its policy would let an anonymous one in.

## When the host cannot protect an endpoint

Publishing fails when:

- The host does not have the policy (`http.route.unknown-policy`).
- Callers cannot sign in to the host, because it lacks the authentication scheme that the policy uses, or any default scheme (`http.route.sign-in-unavailable`).

When a host loses a policy or scheme after the publish, the endpoint closes: it answers `500`, and the log of the host says why. Publishing the version that is already active does not check it again.

## Endpoints that wait inside a workflow

The settings also protect an endpoint in the middle of a workflow, separately from the endpoint that started it. A workflow can take orders from everyone and wait for an approval that only managers may give.

A run keeps the protection that it started to wait with. When you publish a version with another **Authorize** or **Policy**, its endpoint does not reach the runs that already wait, as with a changed path. Finish or cancel those runs first, or publish the old setting again to reach them.

A [standalone HTTP trigger](https://github.com/elsa-workflows/elsa-foundation/blob/main/docs/standalone-triggers.md) on the same path does not resume a protected endpoint either. The trigger has its own setting for who may call it.

## Differences from Elsa 3

- A caller that is signed in but not permitted gets `403`. Elsa 3 answered `401`.
- **Policy** protects the endpoint when **Authorize** is off. Elsa 3 ignored the policy then, and anyone could call.

Imported workflows keep both settings, so add the policies they name to the host before you publish them.

---

[Edit this page on GitHub](https://github.com/elsa-workflows/elsa-foundation/edit/main/website/docs/essentials/protect-http-endpoints.md).
