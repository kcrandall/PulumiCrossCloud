using Pulumi;
using Pulumi.Testing;
using PulumiCrossCloud.Core;
using PulumiCrossCloud.Fly;

namespace PulumiCrossCloud.Provider.Tests;

public sealed class FlyKubernetesClusterTests
{
    [Fact]
    public async Task ReferencesExistingClusterAndProtectsSuppliedCredentials()
    {
        Output<string>? credentials = null;
        string? rawConfig = null;
        string? clusterId = null;
        await Deployment.TestAsync(
            new ReferenceMocks(),
            new TestOptions { IsPreview = false },
            () =>
            {
                var factory = new FlyCloudResourceFactory();
                var cluster = factory.ReferenceKubernetesCluster(
                    "existing-fks",
                    Output.Create("cluster-config")
                );
                Assert.Equal("existing-fks", cluster.Name);
                Assert.Equal(CloudProvider.Fly, cluster.Provider);
                cluster.Arn.Apply(id => clusterId = id);
                credentials = cluster.Kubeconfig;
                credentials.Apply(value => rawConfig = value);
            }
        );

        Assert.True(await Output.IsSecretAsync(credentials!));
        Assert.Equal("cluster-config", rawConfig);
        Assert.Equal("existing-fks", clusterId);
    }

    private sealed class ReferenceMocks : IMocks
    {
        public Task<(string? id, object state)> NewResourceAsync(MockResourceArgs args)
        {
            Assert.DoesNotContain("fly:index/", args.Type ?? string.Empty);
            return Task.FromResult<(string?, object)>(($"{args.Name}-id", args.Inputs));
        }

        public Task<object> CallAsync(MockCallArgs args) => throw new NotSupportedException();
    }
}
