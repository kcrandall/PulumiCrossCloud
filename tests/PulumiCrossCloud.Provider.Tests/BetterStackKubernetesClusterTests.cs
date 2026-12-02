using Pulumi;
using Pulumi.Kubernetes.Core.V1;
using Pulumi.Testing;
using PulumiCrossCloud.BetterStack;

namespace PulumiCrossCloud.Provider.Tests;

public class BetterStackKubernetesClusterTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProvisionsClusterAndWorkersAndOptionallyConnectsWorkloads(bool connect)
    {
        var mocks = new ClusterMocks();
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () =>
            {
                var cluster = new BetterStackKubernetesCluster(
                    "app",
                    new() { Name = "app", TeamId = "team-1" },
                    "worker-type",
                    2
                );
                if (connect)
                {
                    var provider = cluster.CreateProvider(
                        "app-k8s",
                        Output.CreateSecret("example-content")
                    );
                    _ = new Namespace("workloads", new(), new() { Provider = provider });
                }
            }
        );
        Assert.Equal(1, mocks.Clusters);
        Assert.Equal(1, mocks.Pools);
        Assert.Equal(connect, mocks.Connected);
        Assert.Equal(connect, mocks.WorkloadCreated);
    }

    [Theory]
    [InlineData(null, "https://us-west-2a.betterstackcloud.com")]
    [InlineData("https://api.example.test/cloud", "https://api.example.test/cloud")]
    public async Task CreatesWorkloadFromZoneKubeconfigInSameDeployment(
        string? endpoint,
        string expectedBase
    )
    {
        var mocks = new ClusterMocks();
        using var client = new HttpClient(new KubeconfigHandler(expectedBase));
        Output<string>? config = null;
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () =>
            {
                var args = new Pulumi.BetterStack.ProviderArgs { ApiToken = "test-token" };
                if (endpoint != null)
                    args.Endpoint = endpoint;
                else
                    args.AvailabilityZone = "us-west-2a";
                var cloud = new Pulumi.BetterStack.Provider("cloud", args);
                var cluster = new BetterStackKubernetesCluster(
                    "app",
                    new() { Name = "app", TeamId = "team-1" },
                    "worker-type",
                    2,
                    cloud
                )
                {
                    CredentialClient = client,
                };
                PulumiCrossCloud.Core.IKubernetesCluster target = cluster;
                config = target.Kubeconfig;
                _ = new Namespace(
                    "workloads",
                    new(),
                    new() { Provider = cluster.CreateProvider("app-k8s") }
                );
            }
        );
        Assert.True(mocks.WorkloadCreated);
        Assert.True(await Output.IsSecretAsync(config!));
    }

    [Fact]
    public async Task PreviewKeepsKubeconfigUnknownEvenWithKnownResourceIds()
    {
        await Deployment.TestAsync(
            new ClusterMocks(),
            new TestOptions { IsPreview = true },
            () =>
            {
                var cloud = new Pulumi.BetterStack.Provider(
                    "cloud",
                    new() { Endpoint = "https://api.example.test/cloud", ApiToken = "test-token" }
                );
                using var client = new HttpClient(new KubeconfigHandler("unexpected request"));
                var cluster = new BetterStackKubernetesCluster(
                    "app",
                    new() { Name = "app", TeamId = "team-1" },
                    "worker-type",
                    2,
                    cloud
                )
                {
                    CredentialClient = client,
                };
                cluster.Kubeconfig.Apply(value =>
                {
                    Assert.Fail("Preview resolved kubeconfig.");
                    return value;
                });
            }
        );
    }

    [Fact]
    public async Task ParentedClusterAcceptsSuppliedKubeconfigAndRejectsAmbiguousLookup()
    {
        var mocks = new ClusterMocks();
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () =>
            {
                var cloud = new Pulumi.BetterStack.Provider(
                    "cloud",
                    new() { Endpoint = "https://api.example.test", ApiToken = "test-token" }
                );
                var parent = new ComponentResource(
                    "app:index:Cloud",
                    "parent",
                    new ComponentResourceOptions { Providers = { cloud } }
                );
                var cluster = new BetterStackCloudResourceFactory().CreateKubernetesCluster(
                    "app",
                    new(new() { Name = "app", TeamId = "team-1" }, "worker-type", 2),
                    new() { Parent = parent }
                );
                Assert.Throws<InvalidOperationException>(() => cluster.Kubeconfig);
                var factory = (PulumiCrossCloud.Core.IKubernetesClusterFactory<BetterStackKubernetesClusterArgs>)new BetterStackCloudResourceFactory();
                var supplied = factory.CreateKubernetesCluster(
                    "second",
                    new(new() { Name = "second", TeamId = "team-1" }, "worker-type", 2) { Kubeconfig = "example-content" },
                    new() { Parent = parent }
                );
                _ = new Pulumi.Kubernetes.Provider("app-k8s", new() { KubeConfig = supplied.Kubeconfig });
            }
        );
        Assert.True(mocks.Connected);
    }

    private sealed class KubeconfigHandler(string expectedBase) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(
                $"{expectedBase}/v1/kubernetes-clusters/app-id/kubeconfig",
                request.RequestUri?.AbsoluteUri
            );
            Assert.Equal("Bearer test-token", request.Headers.Authorization?.ToString());
            return Task.FromResult(
                new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"kubeconfig":"example-content"}"""),
                }
            );
        }
    }

    private sealed class ClusterMocks : IMocks
    {
        public int Clusters { get; private set; }
        public int Pools { get; private set; }
        public bool Connected { get; private set; }
        public bool WorkloadCreated { get; private set; }

        public Task<(string? id, object state)> NewResourceAsync(MockResourceArgs args)
        {
            switch (args.Type)
            {
                case "betterstack:index/kubernetesCluster:KubernetesCluster":
                    Assert.Equal("team-1", args.Inputs["teamId"]);
                    Clusters++;
                    break;
                case "betterstack:index/kubernetesNodePool:KubernetesNodePool":
                    Assert.Equal(Assert.IsType<string>(args.Name)[..^"-workers".Length] + "-id", args.Inputs["kubernetesClusterId"]);
                    Assert.Equal("worker-type", args.Inputs["serverType"]);
                    Assert.Equal(2, Convert.ToInt32(args.Inputs["nodeCount"]));
                    Pools++;
                    break;
                case "pulumi:providers:kubernetes":
                    Assert.Equal("example-content", args.Inputs["kubeconfig"]);
                    Connected = true;
                    break;
                case "kubernetes:core/v1:Namespace":
                    Assert.EndsWith("::app-k8s-id", args.Provider);
                    WorkloadCreated = true;
                    break;
            }
            return Task.FromResult<(string?, object)>(($"{args.Name}-id", args.Inputs));
        }

        public Task<object> CallAsync(MockCallArgs args) => throw new NotSupportedException();
    }
}
