# DocDrop

A small document drop-box: a signed-in user uploads a document straight to S3, a Lambda function processes it,
and the browser shows its status.

The application is deliberately minimal. It exists to show how **configuration flows automatically** from the
places that own it to every process that needs it: an ECS service, a Lambda function, a browser app, a
developer's F5 and the build agents. Nobody copies values by hand along the way.

> Additional reading: [The Configuration Must Flow](https://renatogolia.com/2026/12/18/the-configuration-must-flow/) (forthcoming).
> The repository stands on its own; the article explains the reasoning in more depth.

- [Architecture](#architecture)
- [Configuration ownership and outlets](#configuration-ownership-and-outlets)
- [Repository layout](#repository-layout)
- [Prerequisites](#prerequisites)
- [Local development (F5)](#local-development-f5)
- [Provisioning](#provisioning)
- [Deployment](#deployment)
- [Security](#security)
- [Validation status](#validation-status)
- [Limitations](#limitations)

## Architecture

```mermaid
flowchart LR
    user([Browser])
    subgraph AWS
        cf[CloudFront]
        s3fe[(S3: frontend)]
        alb[Internal ALB]
        ecs[ECS Fargate: API]
        cognito[Cognito user pool]
        up[(S3: uploads)]
        sqs[[SQS]]
        fn[Lambda: processor]
        db[(PostgreSQL)]
    end

    user -- "static app + /api/*" --> cf
    cf --> s3fe
    cf -- "VPC origin" --> alb --> ecs
    user -- "sign in (PKCE)" --> cognito
    user -- "PUT presigned URL" --> up
    up -- "ObjectCreated" --> sqs --> fn
    ecs -- "metadata, status" --> db
    fn -- "status" --> db
    fn -- "read object" --> up
```

The flow:

1. The user signs in with Cognito (authorization code with PKCE).
2. The browser calls `POST /api/documents`. The API records the document and returns a presigned `PUT` URL.
   The URL is valid for one object key under the caller's prefix (`uploads/{sub}/{document-id}`) and expires
   after a few minutes.
3. The browser uploads directly to S3. S3 sends an `ObjectCreated` notification to SQS.
4. The Lambda function (built on the [Lambda Sharp Template](https://github.com/Kralizek/AWSLambdaSharpTemplate))
   runs simulated processing: size check, SHA-256 and an optional scan. It then records the result.
5. The browser polls `GET /api/documents` and shows the status.

Share links are an optional capability. They are signed with a key from Secrets Manager that is rotated
independently, and they show how a single secret can refresh while everything else stays stable.

## Configuration ownership and outlets

Every value has one **authority**. Terraform publishes values into **outlets**. An outlet is a
consumer-specific contract delivered in whatever way suits that consumer best.

| Authority | Owns | Examples |
| --- | --- | --- |
| Code | Defaults | URL lifetimes, allowed content types, refresh intervals ([`ApiDefaults.cs`](src/DocDrop.Api/Configuration/ApiDefaults.cs), [object configuration provider](https://github.com/Kralizek/ObjectConfigurationExtensions)) |
| Terraform | Infrastructure-derived values and environment decisions | Bucket names, Cognito identifiers, the upload limit, feature flags |
| 1Password | Externally issued credentials | The document scanner API key ([`secrets.tf`](infra/environment/secrets.tf)) |
| Secrets Manager (independent lifecycle) | Rotated secrets | Share-link signing keys ([`scripts/rotate-signing-key.sh`](scripts/rotate-signing-key.sh)) |

```mermaid
flowchart TB
    code[Code defaults]
    tf[Terraform]
    op[1Password]
    sm[(Secrets Manager)]

    tf -- "/docdrop/{env}/api/*" --> ssm_api[(SSM: api outlet)]
    tf -- "/docdrop/{env}/apphost/*" --> ssm_dev[(SSM: apphost outlet)]
    tf -- "environment variables" --> lambda_env[Lambda configuration]
    tf -- "GitHub environment variables" --> gha[GitHub Actions]
    op --> tf
    tf -- "secret values (write-only)" --> sm

    ssm_api -- "read at startup" --> api[ECS API]
    sm -- "known secret, refreshed" --> api
    lambda_env --> fn[Lambda processor]
    sm -- "known secrets at cold start" --> fn
    gha -- "FRONTEND_APPSETTINGS" --> browser[Browser appsettings.json]
    ssm_dev -- "after AWS SSO" --> apphost[Aspire AppHost]
    apphost -- "env vars + appsettings.json" --> local[Local API, processor, frontend]
    code -. "lowest precedence" .-> api
    code -. "lowest precedence" .-> fn
```

| Consumer | Outlet | Delivery |
| --- | --- | --- |
| ECS API | `module "api_outlet"` in [`outlets.tf`](infra/environment/outlets.tf) | Individual hierarchical SSM parameters, read once at startup. Three bootstrap environment variables on the task decide whether to read them and from where. The database connection string is injected by ECS from Secrets Manager. |
| Lambda processor | `processor_environment` in [`processor.tf`](infra/environment/processor.tf) | Plain environment variables, so a cold start makes no SSM call. Secrets are loaded by ARN with the [known-secret provider](https://github.com/Kralizek/AWSSecretsManagerConfigurationExtensions). |
| Browser | `frontend_settings` in [`outlets.tf`](infra/environment/outlets.tf) | Published as the `FRONTEND_APPSETTINGS` GitHub environment variable and written to `appsettings.json` at deployment. Public identifiers only. |
| AppHost (F5) | `module "apphost_outlet"` in [`outlets.tf`](infra/environment/outlets.tf) | SSM, read by the AppHost after AWS SSO. Shared state only: identity settings and the upload limit. |
| Build agents | `build_variables` in [`infra/shared`](infra/shared/main.tf) and `deployment_variables` in [`deployment.tf`](infra/environment/deployment.tf) | Repository and environment variables in GitHub Actions, plus a scoped OIDC role per consumer. |

Some values appear in several outlets on purpose. The upload limit is one Terraform variable, published
to the browser (for feedback), the API (to enforce it at upload) and the processor (to enforce it again).
Copying a value into several outlets doesn't create several sources of truth. The keys Terraform publishes
match the keys each consumer binds, which is a deliberate coupling. [Contract tests](tests/DocDrop.Infrastructure.Tests/OutletContractTests.cs)
fail when the two drift apart.

### Composition and precedence

The API composes its configuration in this order, lowest precedence first
([`ApiConfiguration.cs`](src/DocDrop.Api/Configuration/ApiConfiguration.cs)):

1. Code defaults (`AddObjectAsFallback`).
2. Host defaults (environment variables, command line, user secrets in Development).
3. The SSM outlet, if `ParameterStore:Enabled` is true. The path is
   `/docdrop/{InfrastructureEnvironment}/api/`, and `InfrastructureEnvironment` falls back to the execution
   environment name.
4. The signing-key secret, if the outlet provided `ShareLinks:SigningKeySecretId`. This is the only provider
   that refreshes.
5. Environment variables and the command line again. Custom providers come after the host defaults, so
   re-adding these restores the usual "environment variables win" behavior.

The processor follows the same model with a different delivery
([`ProcessorConfiguration.cs`](src/DocDrop.Processor/Configuration/ProcessorConfiguration.cs)).

Two rules apply throughout:

- Behavior is driven by explicit settings, never by `IsDevelopment()` / `IsProduction()`. Examples are
  `ParameterStore:Enabled`, `Database:ApplySchemaOnStartup` and `ShareLinks:Enabled`.
- Validation follows the lifecycle of the functionality. Essential settings are validated at startup:
  `ValidateOnStart` in the API, and the constructor in the Lambda. Optional capabilities (share links, the
  scanner) are validated when they are used.

Configuration is stable for the lifetime of a process. Changes take effect on restart or redeployment.
The signing key is the only value that refreshes, because it is rotated independently of deployments.

See [docs/configuration-examples.md](docs/configuration-examples.md) for an index of the configuration
examples in the source.

## Repository layout

```text
src/
  DocDrop.Api/          ASP.NET Core minimal API (ECS)
  DocDrop.Processor/    SQS-triggered Lambda function (Lambda Sharp Template)
  DocDrop.Frontend/     Blazor WebAssembly (S3 + CloudFront)
  DocDrop.Documents/    Document model and PostgreSQL store shared by the API and the processor
tools/
  DocDrop.AppHost/      Aspire AppHost for local development
tests/                  NUnit tests; no cloud resources or credentials needed
infra/
  modules/ssm_outlet/   Reusable consumer outlet (parameters + scoped read policy)
  shared/               Account-wide: GitHub OIDC, build role, ECR, artifacts bucket
  environment/          One provisioned environment (development, production, ...)
.github/workflows/      CI (build once, publish artifacts) and Deploy (promote / redeploy)
scripts/                Signing-key rotation
docs/                   Index of configuration examples
```

The .NET build uses central package management ([`Directory.Packages.props`](Directory.Packages.props)) and
shared build settings ([`Directory.Build.props`](Directory.Build.props)): nullable reference types,
analyzers, and warnings treated as errors.

## Prerequisites

To build and test:

- .NET SDK 10.0.100 or later (see [`global.json`](global.json))

To run locally (F5), you also need:

- Docker (for PostgreSQL and [Floci](https://github.com/floci-io/floci), a free, open-source AWS emulator used for S3 and SQS)
- AWS CLI v2 with an AWS SSO (IAM Identity Center) profile named `docdrop-development`, created with
  `aws configure sso`. The profile needs read access to `/docdrop/development/apphost/*`. Terraform creates
  that policy (`apphost_outlet_read_policy_arn`) for you to attach to the developers' permission set.
- A provisioned `development` environment. It provides the shared Cognito user pool.

To provision and deploy:

- Terraform 1.11 or later (for ephemeral resources and write-only attributes)
- An AWS account, an S3 bucket for Terraform state, a GitHub token for the GitHub provider, and optionally a
  1Password service account

## Local development (F5)

```bash
git clone https://github.com/Kralizek/DocDrop.git
cd DocDrop
dotnet run --project tools/DocDrop.AppHost   # or F5 on DocDrop.AppHost
```

The AppHost runs these steps in order ([`AppHost.cs`](tools/DocDrop.AppHost/AppHost.cs)):

1. It validates the AWS SSO session for the `docdrop-development` profile and runs `aws sso login` when the
   session has expired. The device code appears in the AppHost logs. This step adapts
   [Automating AWS SSO Login for Aspire AppHost Startup](https://renatogolia.com/2026/03/15/automating-aws-sso-login-for-aspire-apphost-startup/).
2. It reads the shared Development settings from `/docdrop/development/apphost/` with the official Systems
   Manager configuration provider, the same one the API uses. This happens only after the session is valid:
   both steps run in a single `BeforeStartEvent` handler. Terraform state isn't needed, and nothing is copied
   by hand.
3. It starts the local substitutes: PostgreSQL, plus [Floci](https://github.com/floci-io/floci) for the upload
   bucket and the notification queue, provisioned at startup to mirror Terraform.
4. It starts the API with the same configuration keys it gets in the cloud, delivered as environment
   variables.
5. It runs the processor in the Aspire Lambda emulator, fed by an SQS poller pointed at Floci.
6. It writes the frontend's `wwwroot/appsettings.json` (git-ignored) with the same public contract that the
   deployment writes.

The frontend runs at `http://localhost:5280`. Terraform registers this origin with the Development user pool
through `local_development_origins`.

### Shared versus isolated state

`DocDrop:Identity:Mode` chooses where identities come from:

| | `Shared` (default) | `Local` |
| --- | --- | --- |
| Identities | Development Cognito user pool | A user pool created in Floci's Cognito at startup |
| Settings source | SSM outlet, after AWS SSO | Generated by the AppHost |
| Needs | AWS SSO profile, provisioned `development` environment | Docker only |
| Data (PostgreSQL, bucket, queue, signing key) | Local | Local |

In the default mode, sharing identities saves every developer from running an identity provider. Keeping data
isolated means local uploads never reach the cloud processor, and the cloud processor never writes to a local
database. Shared configuration is not the same thing as shared state. An identity that exists in Cognito has
no matching rows in a fresh local database until it creates some.

### Personal overrides

To try an unmerged feature that needs a different value, add a temporary override to the AppHost user
secrets. It is applied after the shared settings, and the AppHost logs a warning for it:

```bash
dotnet user-secrets --project tools/DocDrop.AppHost set "PersonalOverrides:api:Uploads__MaxDocumentSizeBytes" "52428800"
```

Remove it once the change is merged and Terraform publishes the value.

### Without AWS access

Local identity mode runs everything, sign-in included, without an AWS account:

```bash
dotnet run --project tools/DocDrop.AppHost -- --DocDrop:Identity:Mode=Local
```

The AppHost creates a user pool, a browser app client (authorization code with PKCE) and a test user in
Floci. It then feeds the issuer and client id to the API and the browser, exactly as the shared mode does with
SSM values. Sign in at `http://localhost:5280` as `developer@docdrop.local`. The local-only password is in
[`appsettings.json`](tools/DocDrop.AppHost/appsettings.json) (`DocDrop:Identity:LocalUser`).

Two local-only adjustments, both explicit settings:

- The API accepts an issuer served over plain HTTP (`Authentication:RequireHttpsMetadata=false`). The
  AppHost sets this only when the issuer is `http://`.
- Floci serves the OIDC discovery document without CORS headers (Cognito sends them). The AppHost therefore
  writes a copy next to the frontend and points `Authentication:MetadataUrl` at it.

### Tests

```bash
dotnet test DocDrop.slnx
```

Tests need no AWS credentials, no shared cloud resources, no Docker and no Aspire. They replace the
cloud-backed providers and services with test doubles.

### Browser tests

[`tests/DocDrop.EndToEnd.Tests`](tests/DocDrop.EndToEnd.Tests) drives a running AppHost in local identity
mode with Playwright. It signs in through the managed login page, uploads a file, waits for `Processed`,
creates a share link and resolves it anonymously, then signs out. It is skipped unless
`DOCDROP_E2E_FRONTEND` is set.

```bash
dotnet run --project tools/DocDrop.AppHost -- --DocDrop:Identity:Mode=Local     # terminal 1
pwsh tests/DocDrop.EndToEnd.Tests/bin/Debug/net10.0/playwright.ps1 install chromium   # once, after a build
DOCDROP_E2E_FRONTEND=http://localhost:5280 dotnet test tests/DocDrop.EndToEnd.Tests   # terminal 2
```

Screenshots of each step are saved under the test output's `screenshots/` folder.

### Browser sign-in with Cognito

[`wwwroot/js/cognito-authentication.js`](src/DocDrop.Frontend/wwwroot/js/cognito-authentication.js) adapts
Blazor's OIDC client to Cognito:

- It loads the discovery document itself and passes it to the client.
- It makes silent sign-in fail fast, because Cognito refuses to be framed.
- It signs out in two steps: first Blazor's local sign-out, then Cognito's hosted `/logout`.

## Provisioning

Terraform is applied by people with access to state. CI only validates it.

```bash
# 1. Account-wide resources, once
cd infra/shared
cp backend.hcl.example backend.hcl            # git-ignored; point at your state bucket
cp terraform.tfvars.example terraform.tfvars
export GITHUB_TOKEN=...                       # for repository variables
terraform init -backend-config=backend.hcl
terraform apply

# 2. Each environment
cd ../environment
cp environments/backend.hcl.example environments/development.backend.hcl
cp environments/development.tfvars.example environments/development.tfvars   # fill in shared outputs
terraform init -backend-config=environments/development.backend.hcl
terraform apply -var-file=environments/development.tfvars
```

With `scanner_credentials_source = "onepassword"`, also export `OP_SERVICE_ACCOUNT_TOKEN`. With the default
`"none"`, the scanner stays disabled and 1Password isn't involved.

An apply publishes every outlet:

- the SSM parameters
- the Lambda environment variables
- the GitHub environment (`development`, `production`, ...) with its deployment variables and the
  `FRONTEND_APPSETTINGS` browser contract

Publish additive settings before the code that needs them is deployed. Publication across outlets is not
atomic.

## Deployment

```mermaid
flowchart LR
    push[push to main] --> ci[CI: build + test]
    ci --> publish["publish artifacts<br/>image :sha, processor/sha.zip, frontend/sha.zip"]
    publish --> dev[deploy development]
    manual[manual: environment + sha] --> deploy[deploy any environment]
    publish -. same artifacts .-> deploy
```

- **Build once.** [`ci.yml`](.github/workflows/ci.yml) builds and tests every change. On `main` it also
  publishes three environment-agnostic artifacts, addressed by commit SHA: the API image (immutable ECR
  tags), the processor package and the frontend bundle. The frontend bundle ships with an empty
  `appsettings.json` placeholder.
- **Deploy by version.** [`deploy.yml`](.github/workflows/deploy.yml) takes an environment and a commit SHA.
  It first validates its inputs and the environment's variables, then checks that the artifacts exist.
  Then it deploys:
  - **API**: starts from the task definition Terraform published (`API_TASK_DEFINITION_ARN`), swaps only the
    image, registers a revision and updates the service.
  - **Processor**: uploads the package, publishes a version and moves the `live` alias that the SQS event
    source invokes. Terraform owns the function configuration; CI owns the code.
  - **Frontend**: unpacks the bundle and writes `appsettings.json` from `FRONTEND_APPSETTINGS`. It drops
    precompressed copies (S3 doesn't negotiate encodings), uploads `_framework/*` as immutable and everything
    else as `no-cache`, then invalidates `index.html` and `appsettings.json`.
- **Promote** by running Deploy with another environment and the same SHA.
- **Redeploy after an infrastructure-only change** by running Deploy with the currently deployed SHA. ECS
  picks up the new task definition template, Lambda publishes a version that includes the new
  configuration, and the frontend gets the new public settings, all from the existing artifacts.

## Security

- **No anonymous writes.** The upload bucket blocks public access. Its only write path is a presigned URL that
  the API issues to an authenticated owner for one key under that owner's prefix. The API task role can only
  write under `uploads/`.
- **Ownership comes from the token.** The owner is the Cognito `sub` of an access token issued to the
  expected app client. Another user's document returns 404. The processor checks that the owner in the
  object key matches the stored document.
- **Browser configuration is public.** It contains identifiers and URLs only. Deployment rejects a contract
  that looks like it contains a secret. A public identifier doesn't grant access to anything: the API
  authorizes every request.
- **Scoped identities.** Each consumer reads only its own outlet: the API task role is limited to
  `/docdrop/{env}/api/*`, and developers to `/docdrop/{env}/apphost/*`. The processor reads only the
  secrets it knows by ARN. The build role can only push artifacts. Each environment's deploy role can be
  assumed only from that GitHub environment, and it can't read state or application secrets.
- **Terraform state is a sensitive asset.** Store it in an encrypted bucket with strict access controls.
  Encryption at rest doesn't protect against reads by anyone who has access. Database and signing-key values
  use ephemeral resources and write-only attributes, so they never enter state. The 1Password data source does
  enter state.
- **Precedence is not a security boundary.** Anyone who can set environment variables on a process can
  override its configuration.
- No secrets are committed. A [test](tests/DocDrop.Infrastructure.Tests/SecurityTests.cs) scans the
  repository for common credential formats.

## Validation status

Local runs and CI checks validated the following. Nothing has been deployed to AWS.

| Area | How it was validated |
| --- | --- |
| .NET build | `dotnet build DocDrop.slnx -c Release`: no warnings (warnings are errors) |
| Unit and integration tests | `dotnet test DocDrop.slnx`: 76 tests covering configuration precedence, infrastructure environment selection, authorization and ownership, upload key scoping, validation by lifecycle, signing-key rotation, processing, SSO-before-SSM ordering, outlet contracts, IAM scoping and committed credentials |
| Terraform | `terraform fmt -check -recursive` and `terraform validate` for `infra/shared` and `infra/environment` (provider schemas checked, no plan or apply) |
| Workflows | `actionlint` |
| Local loop | AppHost run with offline shared settings. An object uploaded to Floci S3 produced an `ObjectCreated` notification in Floci SQS. The Aspire SQS poller invoked the processor in the Lambda emulator, and PostgreSQL recorded `Processed` with the expected SHA-256. Also checked: bucket CORS for the local origin, frontend `appsettings.json` materialization, anonymous API requests rejected. |
| Browser flow | Playwright against the AppHost in local identity mode (Floci S3, SQS and Cognito). Covers sign-in through managed login, an upload that reaches `Processed` with the expected SHA-256, a share link resolved anonymously, and sign-out through the hosted logout. |
| Packaging | API container image built with `PublishContainer`. With complete configuration it starts and serves `/api/health`; with a missing essential setting it fails at startup. The processor publishes as a `linux-x64` framework-dependent package. |

Not validated: provisioning and deployment to AWS, SSM retrieval with a real SSO session (Floci's SSM
returned no parameters to the .NET SDK, so the outlet loader is covered by unit tests only), sign-in against a
real Cognito user pool, the CloudFront VPC origin, ECS secret injection, Lambda version and alias behavior, and the
1Password provider with a real account. The code and configuration for these follow the AWS and provider
documentation, but treat them as untested until you apply them in your own account. There are no performance
claims.

## Limitations

- This is a sample, not a document management product. The UI is bare, and processing is simulated.
- Presigned `PUT` URLs can't enforce a size limit. The API checks the declared size, and the processor
  rejects oversized objects after upload.
- CloudFront reaches the internal load balancer over HTTP inside the VPC origin. There is no custom domain or
  TLS certificate beyond the CloudFront default.
- API tasks run in public subnets with public IPs to avoid a NAT gateway. Their security group only accepts
  traffic from the load balancer.
- Changing a value across several outlets is not atomic.
- The database schema is created at startup (`Database:ApplySchemaOnStartup`). There are no migrations.
- Local Lambda emulation (`Aspire.Hosting.AWS`) is marked preview.
- Browser tests need an AppHost that is already running. Starting it from the test with Aspire's testing
  harness stalled before the API and frontend started, and that wasn't investigated further.
- Floci resources run in `us-east-1` locally. Clients that use endpoint overrides would otherwise sign for a
  region the emulator didn't create resources in.

## License

[MIT](LICENSE)
