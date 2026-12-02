using Pulumi;
using PulumiCrossCloud.BetterStack;
using PulumiCrossCloud.Core;

return await Deployment.RunAsync(() =>
{
    var config = new Config();
    Pulumi.Kubernetes.Provider kubernetes;
    if (config.GetBoolean("createCluster") == true)
    {
        var cluster = new BetterStackKubernetesCluster(
            "app",
            new()
            {
                Name = config.Require("clusterName"),
                TeamId = config.Require("teamId"),
                ApiAllowedCidrs = { config.Require("deployCidr") },
                DeletionProtection = config.GetBoolean("deletionProtection") ?? true,
            },
            config.Require("serverType"),
            2
        );
        kubernetes = cluster.CreateProvider("betterstack-cluster");
    }
    else
    {
        kubernetes = new Pulumi.Kubernetes.Provider(
            "betterstack-cluster",
            new() { KubeConfig = config.RequireSecret("kubeconfig") }
        );
    }
    var factory = new BetterStackCloudResourceFactory(kubernetes);
    var registry = new ExternalContainerRegistry("docker-hub", "docker.io");
    var web = factory.CreateCompute(
        "web",
        registry,
        imageName: "library/nginx",
        imageTag: "stable-alpine"
    );
    web.MinCount = 1;
    web.MaxCount = 1;
    web.PortForwardings =
    [
        new()
        {
            Protocol = "HTTP",
            ExternalPort = 80,
            ContainerPort = 80,
        },
    ];
    web.HealthCheckConfiguration = new HealthCheckConfiguration { Path = "/" };
    web.Build();

    return new Dictionary<string, object?> { ["url"] = web.ServiceUrl };
});
