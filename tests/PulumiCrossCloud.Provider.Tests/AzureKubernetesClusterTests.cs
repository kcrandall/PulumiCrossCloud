using System.Text;
using Pulumi;
using Pulumi.AzureNative.ContainerService;
using Pulumi.Testing;
using PulumiCrossCloud.Azure;
using PulumiCrossCloud.Core;
using AzureProvider = Pulumi.AzureNative.Provider;

namespace PulumiCrossCloud.Provider.Tests;

public sealed class AzureKubernetesClusterTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ResolvesUserKubeconfigWhenClusterIdIsKnown(
        bool preview,
        bool overrideProvider
    )
    {
        var mocks = new ClusterMocks(preview, overrideProvider ? "override" : "factory");
        string? contents = null;
        Output<string>? kubeconfig = null;
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = preview },
            () =>
            {
                IKubernetesClusterFactory<ManagedClusterArgs> factory =
                    new AzureCloudResourceFactory(provider: new AzureProvider("factory"));
                var cluster = factory.CreateKubernetesCluster(
                    "app",
                    new() { ResourceGroupName = "compute", ResourceName = "physical" },
                    overrideProvider ? new() { Provider = new AzureProvider("override") } : null
                );
                Assert.Equal(CloudProvider.Azure, cluster.Provider);
                Assert.Equal("app", cluster.Name);
                Assert.Same(Assert.IsType<AzureKubernetesCluster>(cluster).Cluster.Id, cluster.Arn);
                kubeconfig = cluster.Kubeconfig;
                Assert.Same(kubeconfig, cluster.Kubeconfig);
                kubeconfig.Apply(value => contents = value);
            }
        );
        Assert.True(await Output.IsSecretAsync(kubeconfig!));
        Assert.Equal(preview ? 0 : 1, mocks.Reads);
        Assert.Equal(preview ? null : "apiVersion: v1", contents);
    }

    private sealed class ClusterMocks(bool preview, string provider) : IMocks
    {
        public int Reads { get; private set; }

        public Task<(string? id, object state)> NewResourceAsync(MockResourceArgs args)
        {
            if (args.Type == "azure-native:containerservice:ManagedCluster")
            {
                Assert.Contains($"pulumi:providers:azure-native::{provider}::", args.Provider);
                return Task.FromResult<(string?, object)>(
                    (preview ? null : "cluster-id", args.Inputs.SetItem("name", "physical"))
                );
            }
            return Task.FromResult<(string?, object)>(($"{args.Name}-id", args.Inputs));
        }

        public Task<object> CallAsync(MockCallArgs args)
        {
            Reads++;
            Assert.Equal(
                "azure-native:containerservice:listManagedClusterUserCredentials",
                args.Token
            );
            Assert.Contains($"pulumi:providers:azure-native::{provider}::", args.Provider);
            Assert.Equal("compute", args.Args["resourceGroupName"]);
            Assert.Equal("physical", args.Args["resourceName"]);
            return Task.FromResult<object>(
                new Dictionary<string, object>
                {
                    ["kubeconfigs"] = new[]
                    {
                        new Dictionary<string, object>
                        {
                            ["name"] = "clusterUser",
                            ["value"] = Convert.ToBase64String(
                                Encoding.UTF8.GetBytes("apiVersion: v1")
                            ),
                        },
                    },
                }
            );
        }
    }
}
