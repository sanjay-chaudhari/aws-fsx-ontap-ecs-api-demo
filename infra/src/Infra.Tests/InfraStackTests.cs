using Amazon.CDK;
using Amazon.CDK.Assertions;
using Infra;

namespace Infra.Tests;

public class InfraStackTests
{
    private static Template SynthTemplate()
    {
        var app   = new App();
        var stack = new InfraStack(app, "TestStack");
        return Template.FromStack(stack);
    }

    [Fact]
    public void Stack_HasOntapFileSystem()
    {
        SynthTemplate().HasResourceProperties("AWS::FSx::FileSystem", new Dictionary<string, object>
        {
            ["FileSystemType"] = "ONTAP",
            ["StorageCapacity"] = 1024,
            ["OntapConfiguration"] = Match.ObjectLike(new Dictionary<string, object>
            {
                ["DeploymentType"] = "SINGLE_AZ_1",
                ["ThroughputCapacity"] = 128
            })
        });
    }

    [Fact]
    public void Stack_HasStorageVirtualMachineAndVolume()
    {
        var t = SynthTemplate();
        t.HasResourceProperties("AWS::FSx::StorageVirtualMachine", new Dictionary<string, object>
        {
            ["Name"] = "demo-svm"
        });
        t.HasResourceProperties("AWS::FSx::Volume", new Dictionary<string, object>
        {
            ["Name"] = "demo_vol",
            ["OntapConfiguration"] = Match.ObjectLike(new Dictionary<string, object>
            {
                ["JunctionPath"] = "/demo_vol"
            })
        });
    }

    [Fact]
    public void Stack_HasEcsClusterAndEc2Service()
    {
        var t = SynthTemplate();
        t.ResourceCountIs("AWS::ECS::Cluster", 1);
        t.ResourceCountIs("AWS::ECS::Service", 1);
        t.HasResourceProperties("AWS::ECS::TaskDefinition", new Dictionary<string, object>
        {
            ["NetworkMode"] = "bridge"
        });
    }

    [Fact]
    public void Stack_HasEcrRepository()
    {
        SynthTemplate().HasResourceProperties("AWS::ECR::Repository", new Dictionary<string, object>
        {
            ["RepositoryName"] = "fsx-ontap-api"
        });
    }

    [Fact]
    public void Stack_HasAlb()
    {
        SynthTemplate().ResourceCountIs("AWS::ElasticLoadBalancingV2::LoadBalancer", 1);
    }

    [Fact]
    public void Stack_HasRequiredOutputs()
    {
        var outputs = SynthTemplate().FindOutputs("*");
        Assert.Contains("ApiUrl",       outputs.Keys);
        Assert.Contains("EcrRepo",      outputs.Keys);
        Assert.Contains("FileSystemId", outputs.Keys);
        Assert.Contains("SvmId",        outputs.Keys);
    }
}
