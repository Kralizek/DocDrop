#:property ManagePackageVersionsCentrally=false
#:package Amazon.Extensions.Configuration.SystemsManager@7.2.0
#:package AWSSDK.SimpleSystemsManagement@4.1.2.4

using Amazon;
using Amazon.Extensions.NETCore.Setup;
using Amazon.Runtime;
using Amazon.SimpleSystemsManagement;

using Microsoft.Extensions.Configuration;

var endpoint = args.Length == 1 ? new Uri(args[0]) : throw new ArgumentException("Pass the loopback Floci URL.");
if (!endpoint.IsLoopback || endpoint.Scheme != "http")
{
    throw new ArgumentException("The reproduction only targets a loopback HTTP endpoint.");
}

var credentials = new BasicAWSCredentials("local", "local");
const string path = "/docdrop-ssm-repro/apphost";
const string region = "us-east-1";

using var ssm = new AmazonSimpleSystemsManagementClient(credentials, new AmazonSimpleSystemsManagementConfig
{
    ServiceURL = endpoint.ToString(),
    AuthenticationRegion = region,
});

foreach (var queryPath in new[] { path, $"{path}/" })
{
    var page = await ssm.GetParametersByPathAsync(new() { Path = queryPath, Recursive = true, WithDecryption = true });
    Console.WriteLine($"SDK {queryPath}: {page.Parameters?.Count ?? 0} parameters, next page: {page.NextToken is not null}");
}

// With a custom endpoint and no explicit signing region, SDK v4 can use the ambient region
// even though AWSOptions.Region names us-east-1. Make that difference deterministic.
Environment.SetEnvironmentVariable("AWS_REGION", "eu-west-1");
Environment.SetEnvironmentVariable("AWS_IGNORE_CONFIGURED_ENDPOINT_URLS", "false");
Environment.SetEnvironmentVariable("AWS_ENDPOINT_URL_SSM", endpoint.ToString());
using var regionalClient = new AmazonSimpleSystemsManagementClient(credentials, RegionEndpoint.USEast1);
var regionalPage = await regionalClient.GetParametersByPathAsync(new() { Path = $"{path}/", Recursive = true, WithDecryption = true });
Console.WriteLine($"SDK (region + endpoint environment variable): {regionalPage.Parameters?.Count ?? 0} parameters");

IConfiguration ReadOutlet(AWSOptions options) => new ConfigurationBuilder()
    .AddSystemsManager(source =>
    {
        source.Path = $"{path}/";
        source.AwsOptions = options;
    })
    .Build();

var awsOptions = new AWSOptions { Region = RegionEndpoint.USEast1, Credentials = credentials };
const string key = "Authentication:ClientId";
Console.WriteLine($"Official provider (endpoint override only): {ReadOutlet(awsOptions)[key] ?? "<missing>"}");

awsOptions.DefaultClientConfig.AuthenticationRegion = region;
var actual = ReadOutlet(awsOptions)[key];
Console.WriteLine($"Official provider (explicit signing region): {actual ?? "<missing>"}");
return actual == "example-client" ? 0 : 1;
