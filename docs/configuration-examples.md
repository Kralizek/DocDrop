# Configuration examples: where to find them

This page maps the configuration-flow examples discussed in
[The Configuration Must Flow](https://renatogolia.com/2026/12/18/the-configuration-must-flow/) (forthcoming)
to the code in this repository. The source isn't organized around the article. Each example lives where it
naturally belongs, and this page is only an index.

Line ranges refer to the initial version of the repository and may drift. Commit-pinned permalinks are more
stable when quoting.

| # | Example | Where |
| --- | --- | --- |
| 01 | Strongly typed upload configuration contract and options registration | [`src/DocDrop.Api/Configuration/Options.cs`](../src/DocDrop.Api/Configuration/Options.cs#L5-L30) (`StorageOptions`, `UploadPolicyOptions`), registered and validated in [`src/DocDrop.Api/Program.cs`](../src/DocDrop.Api/Program.cs#L13-L21) |
| 02 | Application defaults with the object configuration provider | [`src/DocDrop.Api/Configuration/ApiDefaults.cs`](../src/DocDrop.Api/Configuration/ApiDefaults.cs#L11-L36), registered with `AddObjectAsFallback` in [`ApiConfiguration.cs`](../src/DocDrop.Api/Configuration/ApiConfiguration.cs#L18-L19). The property-initializer alternative for startup-sensitive settings is [`ParameterStoreBootstrapOptions.cs`](../src/DocDrop.Api/Configuration/ParameterStoreBootstrapOptions.cs) |
| 03 | Terraform publishing consumer-specific SSM parameters | [`infra/environment/outlets.tf`](../infra/environment/outlets.tf#L11-L28) (`module "api_outlet"`), using [`infra/modules/ssm_outlet/main.tf`](../infra/modules/ssm_outlet/main.tf#L23-L34) |
| 04 | ECS bootstrap and configuration composition, including environment-variable precedence | Bootstrap variables in [`infra/environment/api.tf`](../infra/environment/api.tf#L112-L121); composition in [`src/DocDrop.Api/Configuration/ApiConfiguration.cs`](../src/DocDrop.Api/Configuration/ApiConfiguration.cs#L14-L48); infrastructure environment override vs. execution environment fallback in [`InfrastructureEnvironment.cs`](../src/DocDrop.Api/Configuration/InfrastructureEnvironment.cs) |
| 05 | Lambda environment-variable injection, reusing the consumption model | [`infra/environment/processor.tf`](../infra/environment/processor.tf#L96-L102) (`processor_environment`) and [`src/DocDrop.Processor/Configuration/ProcessorConfiguration.cs`](../src/DocDrop.Processor/Configuration/ProcessorConfiguration.cs#L21-L54) |
| 06 | Secret identifier and known-secret provider registration with selective refresh | Identifier published as `ShareLinks/SigningKeySecretId` in [`outlets.tf`](../infra/environment/outlets.tf#L11-L28); provider registration in [`ApiConfiguration.cs`](../src/DocDrop.Api/Configuration/ApiConfiguration.cs#L34-L40) and [`ConfigurationProviders.Aws`](../src/DocDrop.Api/Configuration/ApiConfiguration.cs#L56-L68); consumer observing the refresh in [`ShareLinkSigner.cs`](../src/DocDrop.Api/ShareLinks/ShareLinkSigner.cs) |
| 07 | Terraform publishing public frontend and deployment variables | [`infra/environment/outlets.tf`](../infra/environment/outlets.tf#L59-L72) (`frontend_settings`) and [`infra/environment/deployment.tf`](../infra/environment/deployment.tf#L116-L138) (`deployment_variables`, `github_actions_environment_variable`) |
| 08 | Deployment-time public configuration injection into the Blazor artifact | [`.github/workflows/deploy.yml`](../.github/workflows/deploy.yml#L119-L137) ("Deploy frontend"); the build-time placeholder is in [`DocDrop.Frontend.csproj`](../src/DocDrop.Frontend/DocDrop.Frontend.csproj#L16-L33) |
| 09 | Aspire initialization, AWS SSO helper and SSM retrieval in the right order | [`tools/DocDrop.AppHost/AppHost.cs`](../tools/DocDrop.AppHost/AppHost.cs#L13-L21), [`Development/DevelopmentExtensions.cs`](../tools/DocDrop.AppHost/Development/DevelopmentExtensions.cs#L21-L59) and [`Development/SharedDevelopmentSettings.cs`](../tools/DocDrop.AppHost/Development/SharedDevelopmentSettings.cs) (`LoadAsync`: SSO first, then SSM) |
| 10 | Aspire local dependency substitution and configuration injection | [`tools/DocDrop.AppHost/AppHost.cs`](../tools/DocDrop.AppHost/AppHost.cs#L23-L127): PostgreSQL and Floci substitutes, API and processor wiring, browser JSON materialization; personal overrides in [`DevelopmentExtensions.cs`](../tools/DocDrop.AppHost/Development/DevelopmentExtensions.cs#L61-L78) |
| 11 | Selecting the target environment and its deployment configuration | [`.github/workflows/deploy.yml`](../.github/workflows/deploy.yml#L1-L82): `environment` input → GitHub environment → Terraform-published variables and role; inputs validated before any AWS call |
| 12 | Reusing existing artifacts during deployment | Build once in [`.github/workflows/ci.yml`](../.github/workflows/ci.yml#L64-L117) (`publish`); deploy by commit SHA in [`.github/workflows/deploy.yml`](../.github/workflows/deploy.yml#L84-L118) ("Verify artifacts exist", "Deploy API", "Deploy processor") |

## Optional supporting examples

| Example | Where |
| --- | --- |
| Scoped SSM IAM policy | [`infra/modules/ssm_outlet/main.tf`](../infra/modules/ssm_outlet/main.tf#L39-L51) (`data "aws_iam_policy_document" "read"`), attached to the API task role in [`infra/environment/api.tf`](../infra/environment/api.tf#L61-L65) and to developers via [`aws_iam_policy.apphost_outlet_read`](../infra/environment/outlets.tf#L49-L53) |
| Full AppHost | [`tools/DocDrop.AppHost/AppHost.cs`](../tools/DocDrop.AppHost/AppHost.cs) and the [`Development/`](../tools/DocDrop.AppHost/Development) folder |

## Related material that stays in the repository

- 1Password as the authority for an externally issued credential: [`infra/environment/secrets.tf`](../infra/environment/secrets.tf) (`data "onepassword_item"`), consumed by the processor through Secrets Manager.
- Feature flags owned by Terraform: `share_links_enabled` in [`variables.tf`](../infra/environment/variables.tf), published as `ShareLinks/Enabled`.
- Validation by lifecycle: essential options use `ValidateOnStart` ([`Program.cs`](../src/DocDrop.Api/Program.cs)), share links and the scanner validate on use ([`ShareLinkEndpoints.cs`](../src/DocDrop.Api/ShareLinks/ShareLinkEndpoints.cs), [`DocumentScanner.cs`](../src/DocDrop.Processor/Processing/DocumentScanner.cs)), and the processor validates essentials during initialization ([`Function.cs`](../src/DocDrop.Processor/Function.cs)).
- Keeping outlets and consumers aligned: [`tests/DocDrop.Infrastructure.Tests/OutletContractTests.cs`](../tests/DocDrop.Infrastructure.Tests/OutletContractTests.cs).
