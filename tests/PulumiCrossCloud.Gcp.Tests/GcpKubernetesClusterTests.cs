using System.Text.Json;
using Pulumi;
using Pulumi.Gcp.Container;
using Pulumi.Testing;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.Gcp.Tests;

public sealed class GcpKubernetesClusterTests
{
    [Theory]
    [InlineData("public", "203.0.113.4")]
    [InlineData("private", "10.0.0.4")]
    [InlineData("dns", "cluster.example.test")]
    public async Task CreatesClusterAndBuildsSecretKubeconfig(string mode, string host)
    {
        Output<string>? config = null;
        string? content = null;
        string? id = null;
        await Deployment.TestAsync(
            new ClusterMocks(mode),
            new TestOptions { IsPreview = false },
            () =>
            {
                var provider = new Pulumi.Gcp.Provider("factory");
                IKubernetesClusterFactory<ClusterArgs> factory = new GcpCloudResourceFactory(
                    provider
                ) { UseApplicationDefaultCredentialsForKubernetes = mode == "dns" };
                var cluster = factory.CreateKubernetesCluster(
                    "team",
                    new ClusterArgs { Location = "us-central1" },
                    mode == "dns" ? new() { Provider = new Pulumi.Gcp.Provider("override") } : null
                );
                Assert.Equal("team", cluster.Name);
                Assert.Equal(CloudProvider.GCP, cluster.Provider);
                cluster.Arn.Apply(value => id = value);
                config = cluster.Kubeconfig;
                config.Apply(value => content = value);
            }
        );

        Assert.Equal("team-id", id);
        Assert.True(await Output.IsSecretAsync(config!));
        using var document = JsonDocument.Parse(content!);
        var root = document.RootElement;
        var connection = root.GetProperty("clusters")[0].GetProperty("cluster");
        Assert.Equal($"https://{host}", connection.GetProperty("server").GetString());
        Assert.Equal(
            mode != "dns",
            connection.TryGetProperty("certificate-authority-data", out var ca)
        );
        if (mode != "dns")
            Assert.Equal("Y2E=", ca.GetString());
        var exec = root.GetProperty("users")[0].GetProperty("user").GetProperty("exec");
        Assert.Equal(mode == "dns" ? new[] { "--use_application_default_credentials" } : Array.Empty<string>(), exec.GetProperty("args").EnumerateArray().Select(arg => arg.GetString()));
        Assert.Equal("gke-gcloud-auth-plugin", exec.GetProperty("command").GetString());
    }

    private sealed class ClusterMocks(string mode) : IMocks
    {
        public Task<(string? id, object state)> NewResourceAsync(MockResourceArgs args)
        {
            var state = args.Inputs.ToDictionary();
            if (args.Type == "gcp:container/cluster:Cluster")
            {
                var provider = mode == "dns" ? "override" : "factory";
                Assert.Contains($"pulumi:providers:gcp::{provider}::", args.Provider);
                Assert.Equal("us-central1", state["location"]);
                state["endpoint"] = "203.0.113.4";
                if (mode != "dns")
                    state["masterAuth"] = new Dictionary<string, object>
                    {
                        ["clusterCaCertificate"] = "Y2E=",
                    };
                if (mode == "private")
                    state["privateClusterConfig"] = new Dictionary<string, object>
                    {
                        ["enablePrivateEndpoint"] = true,
                        ["privateEndpoint"] = "10.0.0.4",
                    };
                if (mode == "dns")
                    state["controlPlaneEndpointsConfig"] = new Dictionary<string, object>
                    {
                        ["ipEndpointsConfig"] = new Dictionary<string, object>
                        {
                            ["enabled"] = false,
                        },
                        ["dnsEndpointConfig"] = new Dictionary<string, object>
                        {
                            ["endpoint"] = "cluster.example.test",
                        },
                    };
            }
            return Task.FromResult<(string?, object)>(($"{args.Name}-id", state));
        }

        public Task<object> CallAsync(MockCallArgs args) => throw new NotSupportedException();
    }
}
