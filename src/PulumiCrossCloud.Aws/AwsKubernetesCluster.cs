using System.Text.Json;
using Pulumi;
using Pulumi.Aws.Eks;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.Aws;

/// <summary>Credentials the AWS CLI uses when a Kubernetes client requests an EKS token.</summary>
public sealed class AwsEksExecAuthOptions
{
    public Input<string>? Profile { get; init; }
    public Input<string>? RoleArn { get; init; }
}

/// <summary>An EKS control plane. Use Cluster to provision node groups and Fargate profiles.</summary>
public sealed class AwsKubernetesCluster : IKubernetesCluster
{
    public string Name { get; }
    public CloudProvider Provider => CloudProvider.AWS;
    public Output<string> Arn => Cluster.Arn;
    public Cluster Cluster { get; }
    public Output<string> Kubeconfig { get; }

    internal AwsKubernetesCluster(string name, Cluster cluster, AwsEksExecAuthOptions? execAuth)
    {
        Name = name;
        Cluster = cluster;
        Kubeconfig = Output.CreateSecret(
            Output
                .Tuple(
                    cluster.Name,
                    cluster.Endpoint,
                    cluster.CertificateAuthority,
                    cluster.Region,
                    cluster.ClusterId,
                    ResolveExecAuth(execAuth)
                )
                .Apply(values =>
                    SerializeKubeconfig(
                        values.Item1,
                        values.Item2,
                        values.Item3.Data,
                        values.Item4,
                        values.Item5,
                        values.Item6
                    )
                )
        );
    }

    internal static Output<(string Profile, string RoleArn)> ResolveExecAuth(
        AwsEksExecAuthOptions? options
    ) => Output.Tuple((options?.Profile ?? "").ToOutput(), (options?.RoleArn ?? "").ToOutput());

    internal static string SerializeKubeconfig(
        string clusterName,
        string endpoint,
        string? certificateAuthority,
        string region,
        string? clusterId,
        (string Profile, string RoleArn) execAuth
    )
    {
        if (string.IsNullOrWhiteSpace(certificateAuthority))
            throw new InvalidOperationException(
                $"EKS cluster '{clusterName}' did not return certificate authority data."
            );

        var localCluster = !string.IsNullOrWhiteSpace(clusterId);
        List<string> args =
        [
            "eks",
            "get-token",
            localCluster ? "--cluster-id" : "--cluster-name",
            localCluster ? clusterId! : clusterName,
            "--region",
            region,
            "--output",
            "json",
        ];
        if (!string.IsNullOrWhiteSpace(execAuth.Profile))
            args.AddRange(["--profile", execAuth.Profile]);
        if (!string.IsNullOrWhiteSpace(execAuth.RoleArn))
            args.AddRange(["--role-arn", execAuth.RoleArn]);

        var document = new Dictionary<string, object?>
        {
            ["apiVersion"] = "v1",
            ["kind"] = "Config",
            ["current-context"] = clusterName,
            ["clusters"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["name"] = clusterName,
                    ["cluster"] = new Dictionary<string, object?>
                    {
                        ["server"] = endpoint,
                        ["certificate-authority-data"] = certificateAuthority,
                    },
                },
            },
            ["contexts"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["name"] = clusterName,
                    ["context"] = new Dictionary<string, object?>
                    {
                        ["cluster"] = clusterName,
                        ["user"] = clusterName,
                    },
                },
            },
            ["users"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["name"] = clusterName,
                    ["user"] = new Dictionary<string, object?>
                    {
                        ["exec"] = new Dictionary<string, object?>
                        {
                            ["apiVersion"] = "client.authentication.k8s.io/v1beta1",
                            ["command"] = "aws",
                            ["args"] = args,
                        },
                    },
                },
            },
        };
        return JsonSerializer.Serialize(document);
    }
}
