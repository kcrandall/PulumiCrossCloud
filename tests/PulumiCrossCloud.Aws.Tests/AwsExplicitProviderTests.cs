using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using Pulumi;
using Pulumi.Testing;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.Aws.Tests;

public class AwsExplicitProviderTests
{
    private const string ProviderName = "explicit";

    [Theory]
    [InlineData(null, "SEARCH")]
    [InlineData("TIMESERIES", "TIMESERIES")]
    [InlineData("VECTORSEARCH", "VECTORSEARCH")]
    public async Task OpenSearchCreatesNextGenGroupWithZeroMinimumCapacity(string? requested, string expected)
    {
        var mocks = new ProviderRecordingMocks();
        await Deployment.TestAsync(mocks, new TestOptions { IsPreview = false }, () =>
        {
            var factory = new AwsCloudResourceFactory(
                new Pulumi.Aws.Provider(ProviderName, new() { Region = "eu-west-1" })
            );
            factory.CreateSearchDatabase("search", SearchDatabaseType.OpenSearch,
                requested is null ? null : new AwsSearchDatabaseOptions { CollectionType = requested, KmsKeyArn = "arn:aws:kms:eu-west-1:123456789012:key/test" });
        });

        var group = Assert.Single(mocks.Resources, r => r.Type?.EndsWith(":ServerlessCollectionGroup") == true);
        var collection = Assert.Single(mocks.Resources, r => r.Type?.EndsWith(":ServerlessCollection") == true);
        Assert.Equal("NEXTGEN", group.Inputs["generation"]);
        Assert.Equal("ENABLED", group.Inputs["standbyReplicas"]);
        var limits = JsonSerializer.SerializeToElement(group.Inputs["capacityLimits"])[0];
        Assert.Equal(0, limits.GetProperty("minIndexingCapacityInOcu").GetDouble());
        Assert.Equal(0, limits.GetProperty("minSearchCapacityInOcu").GetDouble());
        Assert.Equal(group.Inputs["name"], collection.Inputs["collectionGroupName"]);
        Assert.Equal(expected, collection.Inputs["type"]);
        if (requested is null)
        {
            var policy = Assert.Single(mocks.Resources, r => r.Type?.EndsWith(":ServerlessSecurityPolicy") == true);
            using var document = JsonDocument.Parse((string)policy.Inputs["policy"]);
            Assert.True(document.RootElement.GetProperty("AWSOwnedKey").GetBoolean());
            Assert.Equal("collection/search", document.RootElement.GetProperty("Rules")[0].GetProperty("Resource")[0].GetString());
        }
        else
            Assert.Equal("arn:aws:kms:eu-west-1:123456789012:key/test",
                JsonSerializer.SerializeToElement(collection.Inputs["encryptionConfigs"])[0].GetProperty("kmsKeyArn").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CdnBucket_PreservesLegacyPoliciesWithIdenticalCompleteAccessGrants(
        bool isPublic
    )
    {
        var mocks = new ProviderRecordingMocks();
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () => new AwsBucket("cdn-bucket", isPublic, new BucketCdnConfiguration([]))
        );

        var bucketPolicies = mocks
            .Resources.Where(resource => resource.Type == "aws:s3/bucketPolicy:BucketPolicy")
            .ToArray();
        Assert.Equal(isPublic ? 2 : 1, bucketPolicies.Length);
        var bucketPolicy = Assert.Single(
            bucketPolicies,
            resource => resource.Name == "cdn-bucket-cdn-policy"
        );
        Assert.All(
            bucketPolicies,
            other => Assert.Equal(bucketPolicy.Inputs["policy"], other.Inputs["policy"])
        );
        using var policy = JsonDocument.Parse((string)bucketPolicy.Inputs["policy"]);
        var statements = policy.RootElement.GetProperty("Statement").EnumerateArray().ToArray();
        Assert.Equal(isPublic ? 2 : 1, statements.Length);
        Assert.Contains(
            statements,
            statement => statement.GetProperty("Sid").GetString() == "AllowCloudFrontAccess"
        );
        Assert.Equal(
            isPublic,
            statements.Any(statement =>
                statement.GetProperty("Sid").GetString() == "PublicReadGetObject"
            )
        );
    }

    [Fact]
    public async Task Factory_registers_every_aws_resource_with_its_explicit_provider()
    {
        var mocks = new ProviderRecordingMocks();

        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () =>
            {
                var provider = new Pulumi.Aws.Provider(
                    ProviderName,
                    new Pulumi.Aws.ProviderArgs { Region = "eu-west-1" }
                );
                var factory = new AwsCloudResourceFactory(provider);

                factory.CreateSecret("secret", "value");
                var bucket = factory.CreateBucket(
                    "bucket",
                    isPublic: true,
                    versioningEnabled: true,
                    corsRules: [new CorsRule(["https://app.example.test"], ["GET"], ["*"], [])]
                );
                var topic = factory.CreateTopic("topic");
                factory.CreateQueue("queue", new QueueArgs { SubscribeTo = topic });
                factory.CreateStream("stream");
                var role = factory.CreateRole("role", "{}");
                role.AttachInlinePolicy(
                    "bucket-read",
                    bucket.GetPolicy(BucketPermissions.ReadObject)
                );
                factory.CreateContainerRegistry("registry", createDefaultImage: false);
                var zone = factory.CreateDnsZone("zone", "example.test");
                zone.RegisterRecord(
                    new DnsRecord(
                        DnsRecordType.CNAME,
                        "www.example.test",
                        "target.example.test",
                        "www"
                    )
                );
            }
        );

        var awsResources = mocks
            .Resources.Where(resource => resource.Type?.StartsWith("aws:") == true)
            .ToList();
        var onOtherProviders = awsResources
            .Where(resource => !UsesProvider(resource, "aws", ProviderName))
            .Select(resource => $"{resource.Type}::{resource.Name} -> {resource.Provider}")
            .ToList();

        Assert.True(
            onOtherProviders.Count == 0,
            string.Join(Environment.NewLine, onOtherProviders)
        );
        Assert.Contains(awsResources, resource => resource.Type == "aws:iam/rolePolicy:RolePolicy");
        Assert.Contains(awsResources, resource => resource.Type == "aws:route53/record:Record");

        var queuePolicy = Assert.Single(
            awsResources,
            resource => resource.Type == "aws:sqs/queuePolicy:QueuePolicy"
        );
        using var policy = JsonDocument.Parse((string)queuePolicy.Inputs["policy"]);
        var statement = Assert.Single(policy.RootElement.GetProperty("Statement").EnumerateArray());
        var condition = statement.GetProperty("Condition").GetProperty("ArnEquals");
        Assert.Equal(
            "arn:aws:mock:eu-west-1:123456789012:topic",
            condition.GetProperty("aws:SourceArn").GetString()
        );
        Assert.Single(condition.EnumerateObject());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FixedMachine_preserves_instance_inputs_outputs_and_provider(
        bool publicNetwork
    )
    {
        var mocks = new ProviderRecordingMocks();
        string? arn = null;
        ImmutableArray<string> addresses = default;
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () =>
            {
                var provider = new Pulumi.Aws.Provider(ProviderName);
                IFixedMachineFactory<Pulumi.Aws.Ec2.InstanceArgs> factory =
                    new AwsCloudResourceFactory(provider);
                var args = new Pulumi.Aws.Ec2.InstanceArgs
                {
                    Ami = "ami-123",
                    InstanceType = "t3.micro",
                    AssociatePublicIpAddress = publicNetwork,
                };
                var options = publicNetwork
                    ? new CustomResourceOptions { Provider = new Pulumi.Aws.Provider("override") }
                    : null;
                var machine = factory.CreateMachine("worker-01", args, options);
                Assert.Equal("worker-01", machine.Name);
                Assert.Equal(CloudProvider.AWS, machine.Provider);
                machine.Arn.Apply(value => arn = value);
                machine.PublicAddresses.Apply(value => addresses = value);
            }
        );

        var instance = Assert.Single(
            mocks.Resources,
            resource => resource.Type == "aws:ec2/instance:Instance"
        );
        Assert.True(UsesProvider(instance, "aws", publicNetwork ? "override" : ProviderName));
        Assert.Equal("ami-123", instance.Inputs["ami"]);
        Assert.Equal("t3.micro", instance.Inputs["instanceType"]);
        Assert.Equal("arn:aws:mock:eu-west-1:123456789012:worker-01", arn);
        Assert.Equal(publicNetwork ? ["203.0.113.5"] : Array.Empty<string>(), addresses.ToArray());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Eks_cluster_uses_registered_name_region_and_provider(
        bool overrideProvider,
        bool localCluster
    )
    {
        var mocks = new ProviderRecordingMocks { LocalCluster = localCluster };
        Output<string>? config = null;
        string? configJson = null;
        string? arn = null;
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () =>
            {
                var factory = new AwsCloudResourceFactory(new Pulumi.Aws.Provider(ProviderName));
                IKubernetesClusterFactory<Pulumi.Aws.Eks.ClusterArgs> genericFactory = factory;
                var args = new Pulumi.Aws.Eks.ClusterArgs
                {
                    RoleArn = "role-arn",
                    VpcConfig = new Pulumi.Aws.Eks.Inputs.ClusterVpcConfigArgs()
                    {
                        SubnetIds = ["subnet-a", "subnet-b"],
                    },
                };
                var cluster = overrideProvider
                    ? factory.CreateKubernetesCluster(
                        "control-plane",
                        args,
                        new() { Provider = new Pulumi.Aws.Provider("override") },
                        new()
                        {
                            Profile = "deployment",
                            RoleArn = Output.Create("runtime-role-arn"),
                        }
                    )
                    : genericFactory.CreateKubernetesCluster("control-plane", args);
                Assert.Equal("control-plane", cluster.Name);
                Assert.Equal(CloudProvider.AWS, cluster.Provider);
                Assert.NotNull(Assert.IsType<AwsKubernetesCluster>(cluster).Cluster);
                cluster.Arn.Apply(value => arn = value);
                config = cluster.Kubeconfig;
                config.Apply(value => configJson = value);
            }
        );
        var resource = Assert.Single(mocks.Resources, r => r.Type == "aws:eks/cluster:Cluster");
        Assert.True(UsesProvider(resource, "aws", overrideProvider ? "override" : ProviderName));
        Assert.Equal("role-arn", resource.Inputs["roleArn"]);
        Assert.Equal("arn:aws:mock:eu-west-1:123456789012:control-plane", arn);
        Assert.True(await Output.IsSecretAsync(config!));
        using var document = JsonDocument.Parse(configJson!);
        var root = document.RootElement;
        Assert.Equal("control-plane-generated", root.GetProperty("current-context").GetString());
        var endpoint = root.GetProperty("clusters")[0].GetProperty("cluster");
        Assert.Equal("https://eks.example.test", endpoint.GetProperty("server").GetString());
        Assert.Equal("Y2E=", endpoint.GetProperty("certificate-authority-data").GetString());
        var exec = root.GetProperty("users")[0].GetProperty("user").GetProperty("exec");
        Assert.Equal("aws", exec.GetProperty("command").GetString());
        List<string> expectedArgs =
        [
            "eks",
            "get-token",
            localCluster ? "--cluster-id" : "--cluster-name",
            localCluster ? "outpost-cluster-id" : "control-plane-generated",
            "--region",
            "eu-west-1",
            "--output",
            "json",
        ];
        if (overrideProvider)
            expectedArgs.AddRange(["--profile", "deployment", "--role-arn", "runtime-role-arn"]);
        Assert.Equal(
            expectedArgs,
            exec.GetProperty("args").EnumerateArray().Select(arg => arg.GetString())
        );
    }

    private static bool UsesProvider(MockResourceArgs resource, string package, string name) =>
        resource.Provider?.Contains($"pulumi:providers:{package}::{name}::") == true;

    private sealed class ProviderRecordingMocks : IMocks
    {
        private readonly ConcurrentQueue<MockResourceArgs> _resources = new();

        public bool LocalCluster { get; init; }

        public IEnumerable<MockResourceArgs> Resources => _resources;

        public Task<(string? id, object state)> NewResourceAsync(MockResourceArgs args)
        {
            _resources.Enqueue(args);
            var name = args.Name ?? "resource";
            var state = args.Inputs.ToDictionary(pair => pair.Key, pair => pair.Value);
            state.TryAdd("name", name);
            state.TryAdd("arn", $"arn:aws:mock:eu-west-1:123456789012:{name}");
            if (args.Type == "aws:eks/cluster:Cluster")
            {
                state["name"] = $"{name}-generated";
                state["endpoint"] = "https://eks.example.test";
                state["certificateAuthority"] = new Dictionary<string, string>
                {
                    ["data"] = "Y2E=",
                };
                if (LocalCluster)
                    state["clusterId"] = "outpost-cluster-id";
                state["region"] = "eu-west-1";
            }
            if (args.Type == "aws:ec2/instance:Instance")
            {
                var publicNetwork = (bool)state["associatePublicIpAddress"];
                state["publicIp"] = publicNetwork ? "203.0.113.5" : "";
                state["ipv6Addresses"] = new[] { "2001:db8::1", "fd00::1" };
            }
            if (args.Type == "aws:cloudfront/originAccessIdentity:OriginAccessIdentity")
                state.TryAdd(
                    "iamArn",
                    $"arn:aws:iam::cloudfront:user/CloudFront Origin Access Identity {name}"
                );
            return Task.FromResult<(string? id, object state)>(($"{name}-id", state));
        }

        public Task<object> CallAsync(MockCallArgs args) =>
            Task.FromResult<object>(ImmutableDictionary<string, object>.Empty);
    }
}
