using Pulumi;
using Pulumi.DigitalOcean;
using Pulumi.Testing;
using PulumiCrossCloud.Core;
using PulumiCrossCloud.DigitalOcean;

namespace PulumiCrossCloud.Provider.Tests;

public sealed class DigitalOceanKubernetesClusterTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task UsesNativeClusterAndReadsFreshCredentialsOnDemand(bool custom, bool connect)
    {
        var mocks = new ClusterMocks(custom ? "custom" : "digitalocean-provider");
        Output<string>? credentials = null;
        string? rawConfig = null;
        string? clusterId = null;
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () =>
            {
                IKubernetesClusterFactory<KubernetesClusterArgs> factory =
                    new DigitalOceanCloudResourceFactory();
                var cluster = factory.CreateKubernetesCluster(
                    "logical",
                    new()
                    {
                        Name = "physical",
                        Region = "nyc3",
                        Version = "1.32.2-do.0",
                        NodePool = new Pulumi.DigitalOcean.Inputs.KubernetesClusterNodePoolArgs()
                        {
                            Name = "workers",
                            Size = "s-2vcpu-4gb",
                            NodeCount = 2,
                        },
                    },
                    custom ? new() { Provider = new Pulumi.DigitalOcean.Provider("custom") } : null
                );
                Assert.Equal(CloudProvider.DigitalOcean, cluster.Provider);
                Assert.Equal("logical", cluster.Name);
                Assert.Same(
                    Assert.IsType<DigitalOceanKubernetesCluster>(cluster).Cluster.Id,
                    cluster.Arn
                );
                cluster.Arn.Apply(id => clusterId = id);
                if (connect)
                {
                    credentials = cluster.Kubeconfig;
                    Assert.Same(credentials, cluster.Kubeconfig);
                    credentials.Apply(value => rawConfig = value);
                }
            }
        );

        Assert.Equal("logical-id", clusterId);
        Assert.Equal(connect ? 1 : 0, mocks.Lookups);
        if (connect)
        {
            Assert.Equal("fresh-config", rawConfig);
            Assert.True(await Output.IsSecretAsync(credentials!));
        }
    }

    private sealed class ClusterMocks(string providerName) : IMocks
    {
        public int Lookups { get; private set; }

        public Task<(string? id, object state)> NewResourceAsync(MockResourceArgs args)
        {
            var state = args.Inputs.ToDictionary();
            if (args.Type == "digitalocean:index/kubernetesCluster:KubernetesCluster")
            {
                Assert.Contains($"::{providerName}::", args.Provider);
                Assert.Equal("nyc3", state["region"]);
                Assert.True(state.ContainsKey("nodePool"));
            }
            return Task.FromResult<(string?, object)>(($"{args.Name}-id", state));
        }

        public Task<object> CallAsync(MockCallArgs args)
        {
            Assert.Equal(
                "digitalocean:index/getKubernetesCluster:getKubernetesCluster",
                args.Token
            );
            Assert.Contains($"::{providerName}::", args.Provider);
            Assert.Equal("physical", args.Args["name"]);
            Lookups++;
            return Task.FromResult<object>(
                new Dictionary<string, object>
                {
                    ["kubeConfigs"] = new[]
                    {
                        new Dictionary<string, object> { ["rawConfig"] = "fresh-config" },
                    },
                }
            );
        }
    }
}
