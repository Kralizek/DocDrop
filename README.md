# DocDrop

A small document drop-box: a signed-in user uploads a document straight to S3, a Lambda function processes it,
and the browser shows its status.

The application is deliberately minimal. It exists to show how **configuration flows automatically** from the
places that own it to every process that needs it: an ECS service, a Lambda function, a browser app, a
developer's F5 and the build agents. Nobody copies values by hand along the way.

> Additional reading: [The Configuration Must Flow](https://renatogolia.com/2026/12/18/the-configuration-must-flow/) (forthcoming).
> The repository stands on its own; the article explains the reasoning in more depth.

- [Architecture](#architecture)
- [HTTP API contract](#http-api-contract)
- [Configuration ownership and outlets](#configuration-ownership-and-outlets)
- [Repository layout](#repository-layout)
- [Prerequisites](#prerequisites)
- [Local development (F5)](#local-development-f5)
- [Provisioning](#provisioning)
- [Deployment](#deployment)
- [Database schema and migrations](#database-schema-and-migrations)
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
        mig[ECS task: data migrator]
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
    mig -- "schema, once per deployment" --> db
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

The API and the processor share the document model and its EF Core persistence
([`src/DocDrop.Documents`](src/DocDrop.Documents)). Neither of them creates or changes the database schema.
A third consumer, the data migrator ([`tools/DocDrop.DataMigrator`](tools/DocDrop.DataMigrator)), applies the
migrations as a one-off ECS task before each deployment, and as an Aspire resource before local F5 starts the
API and the processor. See [Database schema and migrations](#database-schema-and-migrations).

Share links are an optional capability. They are signed with a key from Secrets Manager that is rotated
independently, and they show how a single secret can refresh while everything else stays stable.

## HTTP API contract

The API is contract-first. [`src/DocDrop.Api/openapi.yaml`](src/DocDrop.Api/openapi.yaml) is the
authoritative OpenAPI 3.1 description of its routes, payloads, status codes and security requirements.
[MinimalOpenAPI](https://github.com/Kralizek/MinimalOpenApi) generates the request and response types,
handler base classes and endpoint mapping from it during `dotnet build`; the handlers in `src/DocDrop.Api`
implement them. Nothing generated is committed.

[`docs/api-contract.md`](docs/api-contract.md) covers the build workflow, where the handlers live, how
security requirements map to authorization, how to change the API, and the generator limitations and
workarounds.

## Configuration ownership and outlets

Every value has one **authority**. Terraform publishes values into **outlets**. An outlet is a
consumer-specific contract delivered in whatever way suits that consumer best.

| Authority | Owns | Examples |
| --- | --- | --- |
| Code | Defaults | URL lifetimes, allowed content types, refresh intervals ([`ApiDefaults.cs`](src/DocDrop.Api/Configuration/ApiDefaults.cs), [object configuration provider](https://github.com/Kralizek/ObjectConfigurationExtensions)) |
| Terraform | Infrastructure-derived values, environment decisions and generated credentials | Bucket names, Cognito identifiers, the upload limit, feature flags, the database password ([`database.tf`](infra/environment/database.tf)) |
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
    tf -- "connection string" --> ssm_secure[(SSM SecureString)]
    tf -- "environment variables, connection string, scanner key" --> lambda_env[Lambda configuration]
    tf -- "GitHub environment variables" --> gha[GitHub Actions]
    op -- "scanner key" --> tf
    tf -- "signing-key seed (write-only)" --> sm

    ssm_api -- "read at startup" --> api[ECS API]
    ssm_secure -- "ECS secrets, at task start" --> api
    ssm_secure -- "ECS secrets, at task start" --> migrator[ECS data migrator]
    sm -- "known secret, refreshed" --> api
    lambda_env --> fn[Lambda processor]
    gha -- "FRONTEND_APPSETTINGS" --> browser[Browser appsettings.json]
    ssm_dev -- "after AWS SSO" --> apphost[Aspire AppHost]
    apphost -- "env vars + appsettings.json" --> local[Local migrator, API, processor, frontend]
    code -. "lowest precedence" .-> api
    code -. "lowest precedence" .-> fn
```

| Consumer | Outlet | Delivery |
| --- | --- | --- |
| ECS API | `module "api_outlet"` in [`outlets.tf`](infra/environment/outlets.tf) | Individual hierarchical SSM String parameters, read once at startup. Bootstrap variables select the application, the infrastructure environment and whether to read SSM. The database connection string is a separate SecureString parameter outside the outlet path; ECS injects it as `ConnectionStrings__Documents` through the task definition's `secrets` ([`api.tf`](infra/environment/api.tf)). |
| Data migrator (one-off ECS task) | `aws_ecs_task_definition.migrator` in [`migrator.tf`](infra/environment/migrator.tf) | The connection string only, injected as `ConnectionStrings__Documents` from the same SecureString parameter as the API's. No bootstrap variables, no outlet, no task role: the migrator reads nothing else and calls no AWS API. |
| Lambda processor | `processor_environment` in [`processor.tf`](infra/environment/processor.tf) | Environment variables, including the connection string and, when enabled, the scanner key. A cold start makes no SSM or Secrets Manager call. |
| Browser | `frontend_settings` in [`outlets.tf`](infra/environment/outlets.tf) | Published as the `FRONTEND_APPSETTINGS` GitHub environment variable and written to `appsettings.json` at deployment. Public identifiers only. |
| AppHost (F5) | `module "apphost_outlet"` in [`outlets.tf`](infra/environment/outlets.tf) | SSM, read by the AppHost after AWS SSO. Shared state only: identity settings and the upload limit. |
| Build agents | `build_variables` in [`infra/shared`](infra/shared/main.tf) and `deployment_variables` in [`deployment.tf`](infra/environment/deployment.tf) | Repository and environment variables in GitHub Actions, plus a scoped OIDC role per consumer. They include the migrator's task definition, network placement and log group, never the connection string. |

Some values appear in several outlets on purpose. The upload limit is one Terraform variable, published
to the browser (feedback before upload), the API (validation of the declared size before issuing a URL)
and the processor (validation of the actual S3 object size before buffering). The AppHost gets the same
decision from its own SSM outlet and injects it into all three local consumers.
Copying a value into several outlets doesn't create several sources of truth. The keys Terraform publishes
match the keys each consumer binds, which is a deliberate coupling. [Contract tests](tests/DocDrop.Infrastructure.Tests/OutletContractTests.cs)
fail when the two drift apart.

### Composition and precedence

The API composes its configuration in this order, lowest precedence first
([`ApiConfiguration.cs`](src/DocDrop.Api/Configuration/ApiConfiguration.cs)):

1. Code defaults (`AddObjectAsFallback`).
2. Host defaults (environment variables, command line, user secrets in Development).
3. The SSM outlet, if `ParameterStore:Enabled` is true. The path is `/{Application}/{InfrastructureEnvironment}/api/`.
   The application defaults to `docdrop`, and the infrastructure environment falls back to the execution environment.
4. Environment variables and command-line arguments, so they can override the outlet, including its secret
   identifier, feature flag and refresh interval.
5. The known signing-key secret, if share links are enabled and an identifier is configured. This is the only
   provider that refreshes. Environment variables and command-line arguments are reapplied above it.

The processor follows the same model with a different delivery
([`ProcessorConfiguration.cs`](src/DocDrop.Processor/Configuration/ProcessorConfiguration.cs)).

Two rules apply throughout:

- Behavior is driven by explicit settings, never by `IsDevelopment()` / `IsProduction()`. Examples are
  `ParameterStore:Enabled`, `Authentication:RequireHttpsMetadata` and `ShareLinks:Enabled`. Applying the
  database schema is not a setting: it is the data migrator's only job, and no other process does it.
- Validation follows the lifecycle of the functionality. Essential settings are validated at startup:
  `ValidateOnStart` and the database connection string in the API, the constructor in the Lambda, and the
  connection string before the migrator connects. Share links and scanner options are checked on use. A
  configured, enabled secret provider still retrieves its secret during startup; access or connectivity
  errors are not deferred.

Configuration is stable for the lifetime of a process. Changes take effect on restart or redeployment.
The signing key is the only value that refreshes, because it is rotated independently of deployments.

### Sensitive values by lifecycle

How a sensitive value is delivered follows how it changes, not only the fact that it is secret:

| Value | Authority | Changes when | Delivery |
| --- | --- | --- | --- |
| Database connection string | Terraform (`random_password.database` and the RDS endpoint) | Terraform changes it | ECS (API and data migrator): SSM SecureString, injected at task start. Lambda: environment variable. |
| Scanner API key (optional) | 1Password | It is reissued in 1Password and Terraform is applied | Lambda environment variable `Scanner__ApiKey` |
| Share-link signing keys | Secrets Manager, rotated by [`scripts/rotate-signing-key.sh`](scripts/rotate-signing-key.sh) | An operator rotates them, independently of deployments | Known-secret provider with periodic refresh in the API |

The first two never change at runtime, so a runtime lookup would add a dependency, an endpoint and a
permission without adding a lifecycle. Delivering them at provisioning time has consequences:

- **Authorized reads.** The value is readable by anyone who can read the Lambda function configuration
  (`lambda:GetFunction`, `GetFunctionConfiguration`, `ListVersionsByFunction` and the console), the SSM
  parameter, or Terraform state. Lambda and SSM encrypt it at rest; encryption doesn't stop a principal that
  is allowed to read. The deploy role is such a principal (see [Security](#security)).
- **Rotation is a configuration change.** A new value reaches the migrator on its next run, the API when ECS
  starts new tasks, and the processor when Deploy publishes a new Lambda version. Running tasks and the version behind the `live`
  alias keep the old value until then. Rotating the database password is
  `terraform apply -replace=random_password.database`, followed by Deploy with the currently deployed SHA.
  Existing pooled connections survive a password change; new connections from consumers that still hold the
  old value fail until they are redeployed.
- **Size.** Lambda limits the whole environment to 4 KB. A precondition on the function fails the plan above
  that limit; the map is a few hundred bytes today.

Runtime retrieval would mean that the value reaches the function only through its role, and that a refresh
can happen without a deployment. The signing keys need that; the connection string and scanner key don't.

See [docs/configuration-examples.md](docs/configuration-examples.md) for an index of the configuration
examples in the source.

## Repository layout

```text
src/
  DocDrop.Api/          ASP.NET Core minimal API (ECS), generated from openapi.yaml
  DocDrop.Processor/    SQS-triggered Lambda function (Lambda Sharp Template)
  DocDrop.Frontend/     Blazor WebAssembly (S3 + CloudFront)
  DocDrop.Documents/    Document model, EF Core DbContext, mappings and migrations, shared by the API,
                        the processor and the data migrator
tools/
  DocDrop.AppHost/      Aspire AppHost for local development
  DocDrop.DataMigrator/ Applies the migrations once and exits (one-off ECS task, Aspire resource)
tests/                  NUnit tests; no cloud resources or credentials needed (PostgreSQL tests need Docker)
infra/
  modules/ssm_outlet/   Reusable consumer outlet (parameters + scoped read policy)
  shared/               Account-wide: GitHub OIDC, build role, ECR, artifacts bucket
  environment/          One provisioned environment (development, production, ...)
.github/workflows/      CI (build once, publish artifacts) and Deploy (promote / redeploy)
scripts/                Browser test runner, SSM reproduction, signing-key rotation
docs/                   API contract workflow, configuration examples, SSM reproduction instructions
```

The .NET build uses central package management ([`Directory.Packages.props`](Directory.Packages.props)) and
shared build settings ([`Directory.Build.props`](Directory.Build.props)): nullable reference types,
analyzers, and warnings treated as errors. Local .NET tools, `dotnet-ef` included, are pinned in
[`.config/dotnet-tools.json`](.config/dotnet-tools.json); run `dotnet tool restore` once per checkout.

## Prerequisites

To build and test:

- .NET SDK 10.0.400 or later (see [`global.json`](global.json)); MinimalOpenAPI needs it for two-phase generation
- Docker, for the PostgreSQL integration tests

To run locally (F5), you also need:

- Docker (for PostgreSQL and [Floci](https://github.com/floci-io/floci), an AWS emulator for S3, SQS and local Cognito)
- `dotnet tool install --global Amazon.Lambda.TestTool --version 0.14.1` for the local Lambda emulator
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
4. It runs the data migrator once the database is ready. It gets the same contract as on ECS,
   `ConnectionStrings__Documents`, from the database reference.
5. It starts the API with the same configuration keys it gets in the cloud, delivered as environment
   variables, once the migrator has exited successfully. If the migrator fails, the API and the processor
   stay waiting and the dashboard shows the migrator's logs.
6. It runs the processor in the Aspire Lambda emulator, fed by an SQS poller pointed at Floci, also after the
   migration.
7. It writes the frontend's `wwwroot/appsettings.json` (git-ignored) with the same public contract that the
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

PostgreSQL persists across normal F5 runs in a local Docker volume; Floci and the signing key are recreated
on a fresh AppHost start. `DocDrop:Postgres:PersistData=false` opts out of PostgreSQL persistence. A volume
created by an earlier revision, whose API created the schema at startup, is adopted by the migrator on the
first run (see [Existing databases](#existing-databases)).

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

The non-browser tests need no AWS credentials, shared cloud resources or running AppHost. Two kinds of tests
are kept apart:

- The API, processor, AppHost and infrastructure tests replace the database, cloud-backed providers and
  services with test doubles. They need nothing but the SDK.
- [`DocDrop.Database.Tests`](tests/DocDrop.Database.Tests) (category `PostgreSQL`) runs against real
  PostgreSQL 17 in a disposable [Testcontainers](https://dotnet.testcontainers.org/) container, with an empty
  database per test. It covers migration from an empty database, repeated and concurrent migration, adoption
  of a database created by the old startup schema with existing rows, refusal of a drifted one, the EF store
  (ownership, ordering, the 100-document limit, null-preserving status updates, enum storage, concurrent
  scopes), and the migrator executable's exit codes. It needs Docker; exclude it with
  `--filter 'TestCategory!=PostgreSQL'`.

The browser test is skipped unless given a local frontend URL.

### Browser tests

[`scripts/test-browser.ps1`](scripts/test-browser.ps1) runs the Playwright scenario from a checkout with
Docker, PowerShell 7, Aspire CLI and the Lambda Test Tool. It starts an isolated AppHost in local identity
mode with disposable PostgreSQL and an upload limit of 128 bytes, all as explicit AppHost arguments. It waits
for the healthy frontend (which depends on the healthy API, which waits for the migrator), checks that the
migrator finished with exit code 0, and stops its own AppHost in `finally`. The test checks sign-in, the
configured browser upload limit, direct upload, `Processed` and the expected SHA-256, anonymous share
resolution, and hosted sign-out.

```bash
dotnet tool install --global Aspire.Cli --version 17.0.1  # if not installed
dotnet build DocDrop.slnx -c Release
pwsh tests/DocDrop.EndToEnd.Tests/bin/Release/net10.0/playwright.ps1 install chromium
pwsh -NoProfile -File scripts/test-browser.ps1 -NoBuild
```

Use `install --with-deps chromium` on a Linux runner that lacks Chromium's system libraries. Results are
under `TestResults/browser/`, including the TRX, browser log and five screenshots. CI runs the same script
without AWS credentials and attaches its results. For a running local-mode AppHost, use
`DOCDROP_E2E_FRONTEND=http://localhost:5280 dotnet test tests/DocDrop.EndToEnd.Tests`.

The runner uses the CLI instead of Aspire Testing. The in-process harness randomized ports that Floci and
Cognito callbacks require to match; fixing the ports exposed a separate stall where the coordinated
`.NET` build succeeded but the API and frontend never observed the build resource's completion. The CLI
launches the same model and supplies resource health checks and PID-scoped teardown. The trade-off is a
CLI prerequisite and exclusive use of the local test ports (`4566`, `5280`, `5281`, `15280`, `19280`, `20280`).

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

Use the same AWS account and Region for the shared stack and the environments: Lambda expects its
deployment package in an S3 bucket in the function's Region. With `scanner_credentials_source = "onepassword"`,
also export `OP_SERVICE_ACCOUNT_TOKEN`. With the default
`"none"`, the scanner stays disabled and 1Password isn't involved.

An apply publishes every outlet:

- the SSM parameters, including the connection string SecureString
- the Lambda environment variables, including the connection string and the scanner key
- the migrator task definition template, which references the same SecureString
- the GitHub environment (`development`, `production`, ...) with its deployment variables and the
  `FRONTEND_APPSETTINGS` browser contract

Publish additive settings before the code that needs them is deployed. Do not run Deploy concurrently
with a Terraform apply: publication across outlets is not atomic.

### Upgrading an existing deployment to EF Core migrations

Earlier revisions created the schema from the API at startup (`Database/ApplySchemaOnStartup` in the API
outlet). This revision moves that job to the data migrator, which runs before every rollout. Roll out in
this order (no live infrastructure has been upgraded with these steps):

1. **Shared stack.** `terraform apply` in `infra/shared` creates the `docdrop/migrator` ECR repository, lets
   the build role push to it and publishes `MIGRATOR_ECR_REPOSITORY_URL`. Do this before the revision reaches
   `main`: CI's publish job fails when the variable is missing.
2. **CI publishes the migrator image** with the API image when the revision is pushed to `main`.
3. **Each environment.** Add `migrator_ecr_repository_arn` and `migrator_ecr_repository_url` (shared outputs)
   to the variables file and apply. The plan creates the migrator's log group, execution role, task
   definition, security group and database ingress rule, extends the deploy role, adds the `MIGRATOR_*`
   deployment variables and deletes the `Database/ApplySchemaOnStartup` parameter. Running API tasks keep
   the value they read at startup; new code ignores it.
4. **Deploy.** The first migrator run finds the table created by the old startup DDL, verifies it and
   records the initial migration as applied (see [Existing databases](#existing-databases)). The API and the
   processor roll out after it. If the table differs from the old schema, the migrator fails, nothing is
   rolled out, and the previous version keeps running.

### Migrating an existing deployment from Secrets Manager

Earlier revisions kept the connection string and the scanner key in Secrets Manager, and the processor read
them at cold start. Applying this revision in one step would delete those secrets and their permissions while
the running ECS revision and the Lambda version behind `live` still need them. The database password must
also stay the same: Terraform now keeps it in state and cannot read the one it generated before. Roll out in
this order (no live infrastructure has been migrated with these steps):

1. **Adopt the current password** so that nothing rotates. The import reads it from the old secret:

   ```bash
   password=$(aws secretsmanager get-secret-value --secret-id "docdrop/<env>/database" \
     --query SecretString --output text | jq -r .Documents | sed -E 's/.*;Password=([^;]*);.*/\1/')
   terraform import -var-file=environments/<env>.tfvars random_password.database "$password"
   unset password
   ```

   The value is briefly visible to other processes on that machine as a command-line argument. Remove
   `database_password_version` from your variables file; it no longer exists.
2. **Publish the new delivery, keep the old one.** Apply only the new parameter and execution-role grant, the
   task definition template, the Lambda configuration and the deployment variables:

   ```bash
   terraform apply -var-file=environments/<env>.tfvars \
     -target=aws_iam_role_policy.api_execution_connection_string \
     -target=github_actions_environment_variable.deployment
   ```

   The plan should create the SSM parameter and the grant, replace the task definition template, update the
   function configuration, and update the RDS instance's `password` attribute to the value it already has. It
   must not destroy any Secrets Manager resource or change `aws_iam_role_policy.processor`. Running tasks and
   the `live` version keep using Secrets Manager.
3. **Switch the consumers.** Run Deploy with a SHA built from this revision. ECS starts tasks from the new
   template, which injects the SSM parameter; the processor publishes a version whose code and configuration
   no longer use Secrets Manager.
4. **Remove the old delivery.** Run a full `terraform apply`. It deletes the database and scanner secrets
   (scheduled with the default recovery window), their IAM grants and the Secrets Manager VPC endpoint. The
   signing-key secret is untouched.

Rolling back after step 4 to code that reads Secrets Manager needs the old Terraform revision applied first.

The Cognito pool is admin-created-user only. Create a user in the target pool before trying hosted sign-in.
For users of the shared Development pool, attach the AppHost outlet read policy to their SSO permission
set as described in [Prerequisites](#prerequisites).

## Deployment

```mermaid
flowchart LR
    push[push to main] --> ci[CI: build + test]
    ci --> publish["publish artifacts<br/>api and migrator images :sha, processor/sha.zip, frontend/sha.zip"]
    publish --> dev[deploy development]
    manual[manual: environment + sha] --> deploy[deploy any environment]
    publish -. same artifacts .-> deploy
```

- **Build once.** [`ci.yml`](.github/workflows/ci.yml) builds and tests every change, and checks from the
  checked-in tool manifest that the model has no changes missing from the migrations. On `main` it also
  publishes four environment-agnostic artifacts, addressed by commit SHA: the API and data migrator images
  (immutable ECR tags), the processor package and the frontend bundle. The build role must write the S3 package keys
  with `If-None-Match: *`; reruns retain the original archives. CI packages the frontend from a clean
  checkout and verifies that `appsettings.json` is an empty placeholder and local discovery data is absent.
- **Deploy by version.** [`deploy.yml`](.github/workflows/deploy.yml) takes an environment and a commit SHA.
  It first validates its inputs and the environment's variables, then checks that the artifacts exist.
  Then it deploys:
  - **Database**: registers a revision of the Terraform-published migrator task definition with the
    commit's migrator image and runs it once with `run-task`, in the public subnets and security group
    Terraform published. ECS injects the connection string; the workflow never handles it. The step polls
    for at most 15 minutes, then reads the container's exit code, the stop code and reason, and prints the
    migrator's log. A launch failure, a task that never started (for example, an image pull error), a
    non-zero exit or the timeout fails the deployment before anything is rolled out. If the step ends
    early, it stops the task.
  - **API**: starts from the Terraform-published task definition, replaces its image, and applies the
    new revision and `API_DESIRED_COUNT`. The provisioned service starts at zero tasks; deploy waits for
    stability and fails if the service rolled back to a different revision.
  - **Processor**: stages the stored package on `$LATEST` and publishes against the returned code hash
    and revision. The `live` alias moves to the active numbered version the SQS mapping invokes. Terraform
    owns the function configuration; CI owns the code and active version. An existing numbered
    version with matching code and configuration hashes is reused.
  - **Frontend**: unpacks the bundle and writes `appsettings.json` from the validated public contract. It
    discards precompressed files, retains old fingerprinted framework assets for open pages, and publishes
    mutable assets with `no-cache` (the HTML shell last). It waits for the CloudFront invalidation.
- **Promote** by running Deploy with another environment and the same SHA.
- **Redeploy after an infrastructure-only change** by running Deploy with the currently deployed SHA. The
  migrator finds nothing to apply, ECS picks up the new task definition template, Lambda publishes when its configuration changed (including a
  new connection string or scanner key), and the frontend gets the new public settings, all from the
  existing artifacts. The workflow narrows every Lambda response with `--query` or `jq`, so it never prints
  the function's environment.

Deployments are serialized per environment (`concurrency: deploy-<environment>`, never cancelled in
progress), so two migrations or rollouts for the same environment never overlap. GitHub keeps at most one
pending run per group; a newer pending run replaces an older one. The migrator also takes a PostgreSQL
advisory lock, so even two migrators started by hand apply each migration once.

To rotate the signing key independently, an operator with access to that secret can use
[`scripts/rotate-signing-key.sh`](scripts/rotate-signing-key.sh) with the environment name and usual AWS CLI
options. Set `DOCDROP_APPLICATION` if Terraform uses a non-default application name. The script preserves
one previous key; leave time for the maximum link lifetime and provider refresh lag between rotations.

## Database schema and migrations

The schema is code. [`src/DocDrop.Documents`](src/DocDrop.Documents) holds the model, the
[`DocumentsDbContext`](src/DocDrop.Documents/Persistence/DocumentsDbContext.cs), one explicit
[mapping](src/DocDrop.Documents/Persistence/DocumentConfiguration.cs) and the
[migrations](src/DocDrop.Documents/Persistence/Migrations) with their model snapshot. The API and the
processor use [`EfDocumentStore`](src/DocDrop.Documents/Persistence/EfDocumentStore.cs) through
`IDocumentStore`; neither migrates nor calls `EnsureCreated`.

- **Lifetimes.** `AddDocumentStore` registers a pooled `DbContext` and a scoped store. The API resolves
  them per request; the Lambda template creates a scope per S3 record, so records never share a context.
  Npgsql pools the physical connections. Startup only validates the connection string; nothing connects or
  builds the model until the first database call.
- **Mapping.** Table, column, key and index names are explicit and match the schema earlier revisions created
  at startup. Status is stored by name as `text`. Status updates are a single `UPDATE ... WHERE id AND
  owner_id`: a null size or hash keeps the stored value, and the reason is always replaced.

### The data migrator

[`tools/DocDrop.DataMigrator`](tools/DocDrop.DataMigrator) is a generic-host console application. It reads
`ConnectionStrings:Documents` and nothing else, validates it before connecting, takes an advisory lock, adopts
a legacy database if it finds one, and applies pending migrations, each in its own transaction. It exits with
`0` when the database is up to date, `1` when the migration failed, `2` when the configuration is invalid and
`3` when it was stopped (SIGTERM or Ctrl+C cancel the migration; PostgreSQL rolls back the interrupted
transaction). Running it again is a no-op.

| Where | How it runs | Connection string from |
| --- | --- | --- |
| Deployment | One-off ECS task, before the rollout ([`deploy.yml`](.github/workflows/deploy.yml)) | The SSM SecureString, injected by ECS |
| F5 and browser tests | Aspire project resource; the API and the processor wait for its completion ([`AppHost.cs`](tools/DocDrop.AppHost/AppHost.cs)) | The Aspire database reference |
| By hand | `dotnet run --project tools/DocDrop.DataMigrator` | `ConnectionStrings__Documents` or user secrets |

### Changing the schema

Change the model or the mapping, then add a migration from the repository root. No database or credentials
are needed; the design-time factory in the migrator configures the provider without a connection:

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/DocDrop.Documents --startup-project tools/DocDrop.DataMigrator --output-dir Persistence/Migrations
dotnet ef migrations script --idempotent --project src/DocDrop.Documents --startup-project tools/DocDrop.DataMigrator
```

Review the generated migration and the SQL script, and commit both the migration and the updated snapshot.
A test and a CI step fail when the model has changes that no migration captures.

### Backward-compatible evolution

The migrator runs before the new API and processor, but not instead of the old ones: until ECS and the
Lambda alias have moved, the previous version keeps serving against the new schema. A failed rollout or a
rollback leaves it running there for good. Every migration must therefore work with the code currently
deployed:

- Add nullable columns, or columns with defaults; add tables and indexes. These are safe in one deployment.
- Rename or remove in steps (expand and contract): add the new shape, deploy code that writes both and reads
  the new one, backfill, and only in a later deployment drop what the old code needed.
- Keep long data rewrites out of the deployment path, or make them batched and resumable: the deploy step
  stops waiting after 15 minutes, and a migration holds its locks until it commits.

**Rollback limitations.** Migrations are forward-only in this workflow. Redeploying an older SHA runs that
version's migrator, which finds no pending migration and leaves the newer schema in place; it does not
revert anything. A `Down` method exists for each migration, but applying it is a deliberate operator action
(for example, `dotnet ef database update <Previous> --connection ...` from a host that can reach the database),
not something a deployment does. If a migration is wrong, fix it forward with a new one.

**Credential changes.** The migrator receives the connection string the same way the API does. After
`terraform apply -replace=random_password.database`, run Deploy with the deployed SHA: the migrator uses the
new password on its next run, then ECS and Lambda pick it up as described in
[Sensitive values by lifecycle](#sensitive-values-by-lifecycle). Until then, a migrator task started from an
old task definition revision would fail to connect; nothing else is affected.

### Existing databases

Databases created by earlier revisions have the `documents` table and index but no migration history, so the
initial migration would fail on the existing table. The migrator handles them on its own, before migrating:

1. Under the advisory lock and in a transaction, it checks whether the initial migration is recorded. If it
   is, or if there is no `documents` table, it does nothing.
2. It compares the table with the schema the old startup DDL created: every column with its type,
   nullability and default, every constraint and every index, including names. The expected description is
   frozen in [`LegacySchemaAdoption.cs`](tools/DocDrop.DataMigrator/LegacySchemaAdoption.cs). A test checks
   that the initial migration produces exactly the same description.
3. Only on an exact match does it create the history table and record the initial migration as applied, then
   commit. Rows are never read, changed or copied. Later migrations then apply normally.
4. On any difference it stops with exit code `1`, lists the missing and unexpected items, and changes
   nothing. Nothing is dropped or recreated. Resolve the difference by hand (for example, a manually added
   index) and run the migrator again.

The tests run this procedure against a database created with the old DDL and populated with rows, and against
several drifted variants. It has not been run against a live RDS database.

## Security

- **No anonymous writes.** The upload bucket blocks public access. Its only write path is a presigned URL that
  the API issues to an authenticated owner for one key under that owner's prefix. The API task role can only
  write under `uploads/`.
- **Ownership comes from the token.** The owner is the Cognito `sub` of an access token issued to the
  expected app client. Another user's document returns 404. The processor checks that the owner in the
  object key matches the stored document.
- **Browser configuration is public.** It contains identifiers, URLs and the document size limit. Deployment
  rejects fields outside the public contract. A public identifier doesn't grant access to anything: the API
  authorizes every request.
- **Scoped identities.** Each consumer reads only its own outlet: the API task role is limited to
  `/docdrop/{env}/api/*`, and developers to `/docdrop/{env}/apphost/*`. The API execution role can read one
  SecureString parameter, the connection string, to inject it; the task role cannot read it. The migrator's
  execution role reads the same parameter; the migrator has no task role at all. The processor
  has no SSM or Secrets Manager permissions. The build role can only push artifacts. Each environment's deploy
  role can be assumed only from that GitHub environment, and it can't read state, SSM parameters or the
  signing keys. It can run only the migrator's task definition family, only in that environment's cluster,
  pass only that environment's ECS roles, and read only the migrator's log streams.
- **Lambda configuration and deployment identities are sensitive assets.** The processor's environment
  holds the connection string and, when enabled, the scanner key. Every principal that can read the function
  configuration can read them, including the deploy role, which needs `lambda:GetFunction` and
  `lambda:ListVersionsByFunction` to publish versions. Treat access to that role and to the GitHub
  environment that can assume it accordingly.
- **Terraform state is a sensitive asset.** Store it in an encrypted bucket with strict access controls.
  Encryption at rest doesn't protect against reads by anyone who has access. The database password, the
  connection string (in the SSM parameter and the Lambda configuration) and the 1Password scanner key are in
  state. The signing-key seed uses an ephemeral resource and a write-only attribute, so it never enters state.
- **No secrets in public outputs.** The browser settings, the GitHub variables, Terraform outputs and the CI
  artifacts contain no credentials; contract and security tests check the outlets and Terraform files.
- **Precedence is not a security boundary.** Anyone who can set environment variables on a process can
  override its configuration.
- No secrets are committed. A [test](tests/DocDrop.Infrastructure.Tests/SecurityTests.cs) scans the
  repository for common credential formats.

## Validation status

Local runs and CI checks validated the following. Nothing has been deployed to AWS.

| Area | How it was validated |
| --- | --- |
| .NET build | `dotnet build DocDrop.slnx -c Release`: no warnings (warnings are errors), including MinimalOpenAPI diagnostics |
| API contract | The OpenAPI document parses as valid OpenAPI 3.1, and the mapped endpoints match its operations and security requirements. HTTP tests pin member names, media types, status codes and problem bodies. See [`docs/api-contract.md`](docs/api-contract.md#validation). |
| Unit and integration tests | `dotnet test DocDrop.slnx -c Release --no-build --filter 'TestCategory!=EndToEnd'`: configuration precedence, infrastructure environment selection, ownership, upload key scoping, validation by lifecycle, signing-key rotation, processing, SSO-before-SSM ordering, outlet contracts (the migrator's included), sensitive-value delivery (SecureString outside the outlets, direct Lambda environment, Secrets Manager for signing keys only), IAM scoping and committed credentials |
| PostgreSQL | The `PostgreSQL` category against PostgreSQL 17 in Testcontainers: empty, repeated and concurrent migration, legacy adoption with data, drift refusal, the EF store, and the migrator executable's exit codes. See [Tests](#tests). |
| Migration tooling | From a clean checkout: `dotnet tool restore`, `dotnet ef migrations has-pending-model-changes` and an idempotent `migrations script`, without a database (also in CI) |
| Terraform | `terraform fmt -check -recursive` and `terraform validate` for `infra/shared` and `infra/environment` (provider schemas checked, no plan or apply) |
| Workflows | `actionlint`. The Deploy migration step was also run against a stub AWS CLI for success, a non-zero exit, a task that failed to start, a launch failure and a timeout (which stops the task); only success continues. |
| Browser flow | `pwsh -NoProfile -File scripts/test-browser.ps1 -NoBuild`: Playwright against Floci S3, SQS and Cognito, Aspire's Lambda emulator and PostgreSQL. See [Browser tests](#browser-tests) for the exercised flow. |
| SSM provider | [Floci reproduction](docs/floci-ssm.md): with the same path, endpoint and credentials, a mismatched signing region returns an empty result. The unchanged official provider reads the expected value with the explicit signing region. |
| Packaging | API container image built with `PublishContainer`. With complete configuration it starts and serves `/api/health`; with a missing essential setting it fails at startup. The migrator image, built the same way, migrated an empty and a legacy PostgreSQL 17 database, was a no-op on a second run, and exited with `2` without a connection string. The processor publishes as a `linux-x64` framework-dependent package. |

Not validated: provisioning and deployment to AWS, SSM retrieval with a real SSO session, sign-in against a
real Cognito user pool, the CloudFront VPC origin, ECS injection of the SecureString parameter, the migrator as
an ECS task (launch, network path to RDS, IAM conditions, log retrieval), legacy adoption against a live RDS
database, Lambda version and alias behavior, the upgrade steps for existing deployments, and the 1Password
provider with a real account. The code and configuration for these follow the AWS and provider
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
- Rotating the database password or the scanner key needs a Terraform apply and a Deploy. There is no
  automatic rotation for them, and none for the signing keys beyond the operator script.
- Migrations are forward-only in the deployment workflow; there is no automatic schema rollback. Legacy
  databases are adopted automatically only when they match the old startup schema exactly.
- The migrator task runs in the public subnets with a public IP, like the API, to reach ECR, CloudWatch Logs
  and SSM without a NAT gateway or interface endpoints. Its security group accepts no inbound traffic.
- The API uses a release candidate of MinimalOpenAPI (`1.2.0-rc.2`). Its limitations and the workarounds in
  this repository are listed in [`docs/api-contract.md`](docs/api-contract.md#minimalopenapi-limitations-and-workarounds).
  The authored document is not served over HTTP.
- Local Lambda emulation (`Aspire.Hosting.AWS`) is marked preview.
- The deployment is not atomic across components. Fingerprinted frontend assets are retained and may require
  manual pruning once old app shells are no longer in use.
- Floci resources run in `us-east-1` locally. An endpoint override alone does not guarantee that an AWS SDK
  request signs for the Region the emulator uses.

## License

[MIT](LICENSE)
