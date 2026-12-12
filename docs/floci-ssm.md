# Reproducing the Floci SSM region mismatch

With Floci 2.6.0, an SSM path query can return HTTP 200 and no parameters when the SDK signs for a
different Region from the one that holds the parameter. An AWS CLI query can succeed against the same
URL because `--region` determines its signing scope. This is not a missing path or a failed login.

Run this from the repository root in Bash, with Docker, AWS CLI v2 and the .NET 10 SDK. Every request
targets a loopback emulator and uses disposable credentials:

```bash
(
  set -eu
  endpoint=http://127.0.0.1:14566
  docker run --rm -d --name docdrop-ssm-repro -p 127.0.0.1:14566:4566 floci/floci:2.6.0
  trap 'docker stop docdrop-ssm-repro >/dev/null' EXIT
  curl -fsS --retry 10 --retry-connrefused --retry-max-time 30 "$endpoint/_floci/health" >/dev/null

  export AWS_ACCESS_KEY_ID=local AWS_SECRET_ACCESS_KEY=local
  unset AWS_SESSION_TOKEN
  path=/docdrop-ssm-repro/apphost
  aws ssm put-parameter --endpoint-url "$endpoint" --region us-east-1 \
    --name "$path/Authentication/ClientId" --type String --value example-client
  aws ssm get-parameters-by-path --endpoint-url "$endpoint" --region us-east-1 \
    --path "$path/" --recursive --with-decryption --no-paginate --no-cli-pager
  dotnet scripts/reproduce-floci-ssm.cs "$endpoint"
)
```

The [probe](../scripts/reproduce-floci-ssm.cs) pins the same AWS SDK and Systems Manager configuration
provider as DocDrop. The raw SDK with `ServiceURL` and `AuthenticationRegion` returns one parameter
with or without a trailing slash, and there is no next page. The probe then sets `AWS_REGION=eu-west-1`
and `AWS_ENDPOINT_URL_SSM` to reproduce the failure: `AWSOptions.Region = USEast1` alone does not
override the ambient signing Region for this custom endpoint. With
`AWSOptions.DefaultClientConfig.AuthenticationRegion = "us-east-1"`, the official provider loads
`Authentication:ClientId=example-client` again.

A loopback HTTP trace confirmed that the successful requests signed for `us-east-1` and the empty
responses signed for `eu-west-1`. The CLI and raw SDK used the same path, recursive and decryption
settings; the provider included an empty `ParameterFilters` array, which was unchanged when the
explicit signing Region fixed the result. No pagination or credential change was needed.

DocDrop still uses the official provider in the API and in the AppHost's shared mode. Normal AWS
endpoints are not overridden there, and the browser suite uses local identity instead of SSO.
[Provider composition](../tests/DocDrop.Api.Tests/ApiConfigurationTests.cs) and
[SSO-before-SSM ordering](../tests/DocDrop.AppHost.Tests/SharedDevelopmentSettingsTests.cs) are tested
with doubles. This reproduction does not validate AWS SSM or AWS SSO.
