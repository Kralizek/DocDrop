# Configuration examples: where to find them

This page maps the configuration-flow examples discussed in
[The Configuration Must Flow](https://renatogolia.com/2026/12/18/the-configuration-must-flow/) (forthcoming)
to the code in this repository. The source isn't organized around the article. Each example lives where it
naturally belongs, and this page is only an index.

The **excerpt** column identifies one visible block per example. Use the companion references for
context, not as additional visible blocks. Links are repository-relative so they work on branches;
when quoting, generate permalinks from the revision you reviewed.

| # | Example | Excerpt | Companion references |
| --- | --- | --- | --- |
| 01 | Strongly typed upload configuration | [`UploadPolicyOptions`](../src/DocDrop.Api/Configuration/Options.cs#L21-L30) | [Binding and startup validation](../src/DocDrop.Api/Program.cs#L17-L18), [`StorageOptions`](../src/DocDrop.Api/Configuration/Options.cs#L5-L19) |
| 02 | Code-owned defaults with the object configuration provider | [Storage and upload default entries](../src/DocDrop.Api/Configuration/ApiDefaults.cs#L13-L25) | [`AddObjectAsFallback`](../src/DocDrop.Api/Configuration/ApiConfiguration.cs#L19-L20), [bootstrap property initializers](../src/DocDrop.Api/Configuration/ParameterStoreBootstrapOptions.cs#L8-L21) |
| 03 | Terraform publishing consumer-specific SSM parameters | [API outlet module call](../infra/environment/outlets.tf#L11-L28) | [Individual parameter resources](../infra/modules/ssm_outlet/main.tf#L24-L34) |
| 04 | ECS bootstrap, composition and explicit precedence | [Read the selected outlet and restore overrides](../src/DocDrop.Api/Configuration/ApiConfiguration.cs#L22-L37) | [ECS bootstrap environment](../infra/environment/api.tf#L116-L122), [infrastructure vs. execution environment](../src/DocDrop.Api/Configuration/InfrastructureEnvironment.cs#L12-L19) |
| 05 | Lambda receiving config and provisioned credentials by environment variable | [Processor environment map](../infra/environment/processor.tf#L89-L102) | [Attach the map to the function](../infra/environment/processor.tf#L118-L121), [consume it without SSM or Secrets Manager](../src/DocDrop.Processor/Configuration/ProcessorConfiguration.cs#L16-L28), [environment size precondition](../infra/environment/processor.tf#L137-L141) |
| 06 | Known secret with selective refresh | [Signing-key provider registration](../src/DocDrop.Api/Configuration/ApiConfiguration.cs#L66-L72) | [Identifier in the API outlet](../infra/environment/outlets.tf#L23-L25), [enablement and effective refresh interval](../src/DocDrop.Api/Configuration/ApiConfiguration.cs#L39-L49), [signer observing refreshed options](../src/DocDrop.Api/ShareLinks/ShareLinkSigner.cs) |
| 07 | Terraform publishing public browser and deployment variables | [Per-environment GitHub variable resource](../infra/environment/deployment.tf#L133-L140) | [Deploy identifiers and JSON value](../infra/environment/deployment.tf#L116-L131), [public settings map](../infra/environment/outlets.tf#L59-L72) |
| 08 | Deployment-time Blazor config materialization | [Unpack the existing bundle and replace the public JSON](../.github/workflows/deploy.yml#L168-L173) | [Validate the exact public contract](../.github/workflows/deploy.yml#L77-L89), [upload and cache policy](../.github/workflows/deploy.yml#L175-L183), [build placeholder](../src/DocDrop.Frontend/DocDrop.Frontend.csproj#L16-L33) |
| 09 | Aspire initialization with SSO before SSM | [`BeforeStartEvent` registration](../tools/DocDrop.AppHost/Development/DevelopmentExtensions.cs#L21-L39) | [Shared-mode setup](../tools/DocDrop.AppHost/AppHost.cs#L45-L52), [SSO then load](../tools/DocDrop.AppHost/Development/SharedDevelopmentSettings.cs#L66-L80), [official SSM provider](../tools/DocDrop.AppHost/Development/SharedDevelopmentSettings.cs#L26-L44) |
| 10 | Aspire substituting dependencies and injecting settings | [API references, readiness and environment](../tools/DocDrop.AppHost/AppHost.cs#L91-L113) | [Local PostgreSQL and Floci](../tools/DocDrop.AppHost/AppHost.cs#L56-L67), [processor and frontend wiring](../tools/DocDrop.AppHost/AppHost.cs#L121-L181), [personal overrides](../tools/DocDrop.AppHost/Development/DevelopmentExtensions.cs#L45-L58) |
| 11 | Selecting a deployment environment and its outlet | [Bind the selected GitHub environment and artifact version](../.github/workflows/deploy.yml#L41-L45) | [Manual inputs](../.github/workflows/deploy.yml#L16-L25), [validate before assuming the AWS role](../.github/workflows/deploy.yml#L50-L94) |
| 12 | Reusing existing artifacts by immutable revision | [Verify the existing artifacts for the selected SHA](../.github/workflows/deploy.yml#L96-L103) | [Publish archives once](../.github/workflows/ci.yml#L148-L162), [deploy a processor version using stored code and current configuration](../.github/workflows/deploy.yml#L132-L159), [deploy the API from a Terraform task template](../.github/workflows/deploy.yml#L107-L128) |

## Optional supporting examples

| Example | Where |
| --- | --- |
| Scoped SSM IAM policy | [`infra/modules/ssm_outlet/main.tf`](../infra/modules/ssm_outlet/main.tf#L40-L52) (`data "aws_iam_policy_document" "read"`), attached to the API task role in [`infra/environment/api.tf`](../infra/environment/api.tf#L65-L69) and to developers via [`aws_iam_policy.apphost_outlet_read`](../infra/environment/outlets.tf#L49-L53) |
| SecureString injection of the ECS connection string | [SecureString parameter outside the outlet](../infra/environment/database.tf#L79-L87), [task definition `secrets`](../infra/environment/api.tf#L124-L126), [execution-role grant for that parameter](../infra/environment/api.tf#L43-L57) |
| Full AppHost | [`tools/DocDrop.AppHost/AppHost.cs`](../tools/DocDrop.AppHost/AppHost.cs) and the [`Development/`](../tools/DocDrop.AppHost/Development) folder |

## Related material that stays in the repository

- 1Password as the authority for an externally issued credential: [`infra/environment/secrets.tf`](../infra/environment/secrets.tf) (`data "onepassword_item"`), delivered by Terraform straight into the processor's environment as `Scanner__ApiKey` ([`processor.tf`](../infra/environment/processor.tf#L100)).
- Feature flags owned by Terraform: `share_links_enabled` in [`variables.tf`](../infra/environment/variables.tf), published as `ShareLinks/Enabled`.
- Validation by lifecycle: essential options use `ValidateOnStart` ([`Program.cs`](../src/DocDrop.Api/Program.cs)), share links and the scanner validate on use ([`CreateShareLinkEndpoint.cs`](../src/DocDrop.Api/ShareLinks/CreateShareLinkEndpoint.cs), [`DocumentScanner.cs`](../src/DocDrop.Processor/Processing/DocumentScanner.cs)), and the processor validates essentials during initialization ([`Function.cs`](../src/DocDrop.Processor/Function.cs)).
- Choosing delivery by lifecycle (SSM SecureString, Lambda environment, Secrets Manager for the independently rotated signing keys only) and its trade-offs: [README, Sensitive values by lifecycle](../README.md#sensitive-values-by-lifecycle).
- Keeping outlets and consumers aligned: [`tests/DocDrop.Infrastructure.Tests/OutletContractTests.cs`](../tests/DocDrop.Infrastructure.Tests/OutletContractTests.cs).
