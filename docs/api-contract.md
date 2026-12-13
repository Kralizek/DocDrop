# HTTP API contract

The API is contract-first. [`src/DocDrop.Api/openapi.yaml`](../src/DocDrop.Api/openapi.yaml) (OpenAPI 3.1) is
the authoritative description of every route, request and response body, status code, media type and security
requirement. [MinimalOpenAPI](https://github.com/Kralizek/MinimalOpenApi) (MOA) reads it at build time and
generates the request and response types, one handler base class per operation and the endpoint mapping.
The application supplies only the handlers.

- [Build workflow](#build-workflow)
- [Where things live](#where-things-live)
- [Security and response ownership](#security-and-response-ownership)
- [Changing the API](#changing-the-api)
- [Validation](#validation)
- [Behavior differences from the code-first API](#behavior-differences-from-the-code-first-api)
- [MinimalOpenAPI limitations and workarounds](#minimalopenapi-limitations-and-workarounds)

## Build workflow

There is no separate generation step and nothing generated is committed. The `MinimalOpenAPI` package
([`Directory.Packages.props`](../Directory.Packages.props)) is a source generator. The document is registered
in [`DocDrop.Api.csproj`](../src/DocDrop.Api/DocDrop.Api.csproj):

```xml
<OpenApi Include="openapi.yaml" ExcludeStatusCodesFromHandlers="401;403" />
```

`dotnet build` from a clean checkout generates everything. The .NET SDK 10.0.400 or later
([`global.json`](../global.json)) runs MOA's two-phase generation, which also produces a System.Text.Json
source-generated context for the contract types.

The project emits the generated files for inspection under
`src/DocDrop.Api/obj/<Configuration>/net10.0/generated/MinimalOpenAPI/`:

| Generated | Namespace | Contents |
| --- | --- | --- |
| `Schemas/Openapi.Dtos.g.cs` | `DocDrop.Api.Openapi.Contracts` | One record per component schema, the `DocumentStatus` enum |
| `Operations/*EndpointBase.g.cs` | `DocDrop.Api.Openapi.Endpoints` | Handler base classes with typed `HandleAsync` signatures, problem result types |
| `Operations/*EndpointConfigurationBase.g.cs` | `DocDrop.Api.Openapi.Endpoints` | Per-operation endpoint configuration hooks |
| `Infrastructure/*.g.cs` | | Route mapping and metadata, DI registration, JSON context |

Never edit generated files: change the document and rebuild.

## Where things live

| Concern | Location |
| --- | --- |
| Contract | [`src/DocDrop.Api/openapi.yaml`](../src/DocDrop.Api/openapi.yaml) |
| Registration | [`Program.cs`](../src/DocDrop.Api/Program.cs): `AddMinimalOpenApi()` and `MapMinimalOpenApiEndpoints()` |
| Document handlers | [`Documents/`](../src/DocDrop.Api/Documents): `CreateDocumentEndpoint`, `ListDocumentsEndpoint`, `GetDocumentEndpoint`, and the domain-to-contract mapping in `DocumentContracts` |
| Share-link handlers | [`ShareLinks/`](../src/DocDrop.Api/ShareLinks): `CreateShareLinkEndpoint`, `GetSharedDocumentEndpoint` |
| Health, anonymous operations, request access | [`Http/`](../src/DocDrop.Api/Http) |

Handlers contain transport concerns only: binding the contract types to the document store, the upload URL
issuer and the share-link signer. Configuration composition ([`Configuration/`](../src/DocDrop.Api/Configuration)),
options validation by lifecycle and authentication are unchanged and independent of the contract.

## Security and response ownership

The document declares a bearer `cognito` scheme as its top-level requirement. Health and share-link
resolution override it with `security: []`. The application mirrors that:

- `MapMinimalOpenApiEndpoints().RequireAuthorization(DocumentOwnerPolicy)` protects every generated operation.
  A new operation is protected unless the contract and the code both make it anonymous.
- [`Http/EndpointConfiguration.cs`](../src/DocDrop.Api/Http/EndpointConfiguration.cs) marks `getHealth` and
  `getSharedDocument` anonymous through their generated configuration hooks.

MOA does not turn security requirements into authorization; a [test](../tests/DocDrop.Api.Tests/OpenApiContractTests.cs)
checks that each endpoint's authorization matches its requirement.

The contract lists 401 and 403 on owner operations. The JWT bearer handler and the `DocumentOwner` policy
produce them, with empty bodies, so `ExcludeStatusCodesFromHandlers="401;403"` keeps them out of the
handler signatures. Every other declared status is produced by a handler.

## Changing the API

1. Edit `openapi.yaml`. Give each operation a unique `operationId`.
2. Build. Read the generated `HandleAsync` signature and types; don't guess them.
3. Implement or update the handler that derives from `<OperationId>EndpointBase`. Use the operation's
   `<OperationId>EndpointConfigurationBase` only for endpoint conventions such as `AllowAnonymous()`.
4. Add HTTP-level tests. [`OpenApiContractTests`](../tests/DocDrop.Api.Tests/OpenApiContractTests.cs) fails
   when the mapped endpoints and the document disagree.

Don't add `app.Map*` routes beside the generated ones: anything outside the document is an undocumented API.

The frontend keeps its own hand-written client types in
[`DocumentsClient.cs`](../src/DocDrop.Frontend/Services/DocumentsClient.cs). They match the wire format;
generating a client from the document is out of scope.

## Validation

- [`OpenApiContractTests`](../tests/DocDrop.Api.Tests/OpenApiContractTests.cs) parses the document with
  `Microsoft.OpenApi`, requires it to be valid OpenAPI 3.1 with unique operation IDs, and compares it with the
  application's endpoints: method, path, operation ID and authorization.
- [`HttpContractTests`](../tests/DocDrop.Api.Tests/HttpContractTests.cs) pins the wire behavior: JSON member
  names, `null` versus omitted members, `Location`, media types, empty versus problem bodies, route
  constraints, and 401/403 for every owner operation.
- [`DocumentEndpointTests`](../tests/DocDrop.Api.Tests/DocumentEndpointTests.cs) covers ownership, upload key
  scoping and configuration-driven behavior, and the browser test exercises the frontend against the API.

The upload policy (allowed content types and maximum size) is configuration-owned, so the handler enforces it
and reports all violations together. The contract describes it in prose instead of as schema constraints, and
the project doesn't call `AddValidation()`; no generated constraint depends on it.

## Behavior differences from the code-first API

The migration preserves routes, the `{id:guid}` constraint, JSON member names, status codes, media types,
`Location`, the problem details fields (`type`, `title`, `status`, `detail`, `errors`, `traceId`) and the
anonymous share resolution. Two responses changed, both because the contract can describe only one body per
status:

| Request | Before | After |
| --- | --- | --- |
| `POST /api/documents` with members missing from the body | 400 validation problem listing them | 400 with an empty body, as for any malformed body. The contract lists the members as required, so binding rejects their absence. Present but invalid values (including `null`) still return the validation problem. |
| `POST /api/documents/{id}/share` for a missing or foreign document, with share links enabled | 404 with an empty body | 404 problem details without `detail`. The disabled case already returned a 404 problem; OpenAPI can't declare an optional body for one status. |

The frontend checks only the status codes, so neither change affects it.

## MinimalOpenAPI limitations and workarounds

The API uses MOA `1.2.0-rc.3`. The workarounds needed with `1.2.0-rc.1` and `1.2.0-rc.2` are gone:

- **Problem details are ASP.NET Core's types.** The `ProblemDetails` and `HttpValidationProblemDetails`
  components are mapped to `Microsoft.AspNetCore.Mvc.ProblemDetails` and
  `Microsoft.AspNetCore.Http.HttpValidationProblemDetails` with `<MinimalOpenApiType>` in
  [`DocDrop.Api.csproj`](../src/DocDrop.Api/DocDrop.Api.csproj)
  ([MinimalOpenApi#201](https://github.com/Kralizek/MinimalOpenApi/issues/201)). Generated problem results
  are written through `IProblemDetailsService`, so `AddProblemDetails()` adds `type`, `title` and `traceId`
  ([MinimalOpenApi#202](https://github.com/Kralizek/MinimalOpenApi/issues/202)), and
  [`RequestContext`](../src/DocDrop.Api/Http/RequestContext.cs) only sets the status, detail and errors.
- **Unset optional members are omitted.** Generated records omit unset optional members whose schema doesn't
  permit `null` ([MinimalOpenApi#203](https://github.com/Kralizek/MinimalOpenApi/issues/203)), so the
  `ContractJson` resolver modifier was removed. Every nullable member of the contract's own schemas is
  required, so it is always written.
- **Handlers reach the request through constructor injection.** `HandleAsync` receives only the contract
  inputs, so the authenticated user comes from `IHttpContextAccessor`, through `RequestContext`. This is the
  approach MOA documents ([MinimalOpenApi#204](https://github.com/Kralizek/MinimalOpenApi/issues/204)).

Remaining limitations: `const` isn't generated (the health `status` is a plain `string`,
[MinimalOpenApi#205](https://github.com/Kralizek/MinimalOpenApi/issues/205)), and `format: uri` generates
`string` with `[Url]` rather than `Uri` ([MinimalOpenApi#207](https://github.com/Kralizek/MinimalOpenApi/issues/207)).
