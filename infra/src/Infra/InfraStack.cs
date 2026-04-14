using Amazon.CDK;
using Amazon.CDK.AWS.EC2;
using Amazon.CDK.AWS.ECR;
using Amazon.CDK.AWS.ECS;
using Amazon.CDK.AWS.ElasticLoadBalancingV2;
using Amazon.CDK.AWS.IAM;
using Amazon.CDK.AWS.Logs;
using Constructs;
using System.Collections.Generic;
using Fsx  = Amazon.CDK.AWS.FSx;
using Elb  = Amazon.CDK.AWS.ElasticLoadBalancingV2;

namespace Infra;

public class InfraStack : Stack
{
    public InfraStack(Construct scope, string id, IStackProps? props = null) : base(scope, id, props)
    {
        // ── VPC ──────────────────────────────────────────────────────────────
        var vpc = new Vpc(this, "FsxVpc", new VpcProps
        {
            MaxAzs = 2,
            SubnetConfiguration =
            [
                new SubnetConfiguration { Name = "Private", SubnetType = SubnetType.PRIVATE_WITH_EGRESS, CidrMask = 24 },
                new SubnetConfiguration { Name = "Public",  SubnetType = SubnetType.PUBLIC,              CidrMask = 24 }
            ]
        });

        // ── FSx security group ───────────────────────────────────────────────
        var fsxSg = new SecurityGroup(this, "FsxSg", new SecurityGroupProps
        {
            Vpc = vpc, Description = "FSx ONTAP", AllowAllOutbound = true
        });
        fsxSg.AddIngressRule(Peer.Ipv4(vpc.VpcCidrBlock), Port.Tcp(111),  "NFS portmapper");
        fsxSg.AddIngressRule(Peer.Ipv4(vpc.VpcCidrBlock), Port.Tcp(635),  "NFS mount");
        fsxSg.AddIngressRule(Peer.Ipv4(vpc.VpcCidrBlock), Port.Tcp(2049), "NFS");
        fsxSg.AddIngressRule(Peer.Ipv4(vpc.VpcCidrBlock), Port.Tcp(445),  "SMB");
        fsxSg.AddIngressRule(Peer.Ipv4(vpc.VpcCidrBlock), Port.Tcp(3260), "iSCSI");

        var privateSubnets = vpc.SelectSubnets(new SubnetSelection { SubnetType = SubnetType.PRIVATE_WITH_EGRESS });

        // ── FSx ONTAP ────────────────────────────────────────────────────────
        var fileSystem = new Fsx.CfnFileSystem(this, "OntapFileSystem", new Fsx.CfnFileSystemProps
        {
            FileSystemType = "ONTAP",
            StorageCapacity = 1024,
            SubnetIds = [privateSubnets.SubnetIds[0]],
            SecurityGroupIds = [fsxSg.SecurityGroupId],
            OntapConfiguration = new Fsx.CfnFileSystem.OntapConfigurationProperty
            {
                DeploymentType = "SINGLE_AZ_1",
                ThroughputCapacity = 128,
                AutomaticBackupRetentionDays = 0
            }
        });

        var svm = new Fsx.CfnStorageVirtualMachine(this, "OntapSvm", new Fsx.CfnStorageVirtualMachineProps
        {
            FileSystemId = fileSystem.Ref,
            Name = "demo-svm",
            RootVolumeSecurityStyle = "UNIX"
        });

        var volume = new Fsx.CfnVolume(this, "OntapVolume", new Fsx.CfnVolumeProps
        {
            Name = "demo_vol",
            VolumeType = "ONTAP",
            OntapConfiguration = new Fsx.CfnVolume.OntapConfigurationProperty
            {
                JunctionPath = "/demo_vol",
                SizeInMegabytes = "10240",
                StorageEfficiencyEnabled = "true",
                StorageVirtualMachineId = svm.Ref
            }
        });

        // ── ECR repository ───────────────────────────────────────────────────
        var repo = new Repository(this, "ApiRepo", new RepositoryProps
        {
            RepositoryName = "fsx-ontap-api",
            RemovalPolicy  = RemovalPolicy.DESTROY,
            EmptyOnDelete  = true
        });

        // ── ECS cluster (EC2 launch type) ────────────────────────────────────
        var cluster = new Cluster(this, "Cluster", new ClusterProps { Vpc = vpc });

        var asg = cluster.AddCapacity("Capacity", new AddCapacityOptions
        {
            InstanceType = InstanceType.Of(InstanceClass.T3, InstanceSize.SMALL),
            DesiredCapacity = 1,
            VpcSubnets = new SubnetSelection { SubnetType = SubnetType.PRIVATE_WITH_EGRESS }
        });

        // Allow ECS instances to reach FSx
        fsxSg.AddIngressRule(Peer.SecurityGroupId(asg.Connections.SecurityGroups[0].SecurityGroupId),
            Port.AllTraffic(), "ECS to FSx");

        // User data: mount FSx NFS before ECS agent starts
        // NFS host injected at deploy time via CFN parameter substitution
        asg.AddUserData(
            "yum install -y nfs-utils",
            "mkdir -p /mnt/fsx",
            $"echo '{svm.AttrStorageVirtualMachineId}.{fileSystem.Ref}.fsx.{this.Region}.amazonaws.com:/demo_vol /mnt/fsx nfs defaults 0 0' >> /etc/fstab",
            "mount -a || true"
        );

        // ── Task definition ──────────────────────────────────────────────────
        var taskRole = new Role(this, "TaskRole", new RoleProps
        {
            AssumedBy = new ServicePrincipal("ecs-tasks.amazonaws.com")
        });
        taskRole.AddManagedPolicy(ManagedPolicy.FromAwsManagedPolicyName("CloudWatchLogsFullAccess"));

        var taskDef = new Ec2TaskDefinition(this, "TaskDef", new Ec2TaskDefinitionProps
        {
            TaskRole = taskRole,
            NetworkMode = NetworkMode.BRIDGE
        });

        // Bind-mount the host NFS path into the container
        taskDef.AddVolume(new Amazon.CDK.AWS.ECS.Volume
        {
            Name = "fsx-vol",
            Host = new Host { SourcePath = "/mnt/fsx" }
        });

        var container = taskDef.AddContainer("ApiContainer", new ContainerDefinitionOptions
        {
            Image = ContainerImage.FromEcrRepository(repo, "latest"),
            MemoryLimitMiB = 512,
            Environment = new Dictionary<string, string>
            {
                ["FSX_MOUNT_PATH"] = "/mnt/fsx",
                ["ASPNETCORE_URLS"] = "http://+:8080"
            },
            Logging = LogDriver.AwsLogs(new AwsLogDriverProps
            {
                StreamPrefix = "fsx-ontap-api",
                LogGroup = new LogGroup(this, "ApiLogs", new LogGroupProps
                {
                    Retention = RetentionDays.ONE_WEEK,
                    RemovalPolicy = RemovalPolicy.DESTROY
                })
            })
        });

        container.AddPortMappings(new PortMapping { ContainerPort = 8080 });

        container.AddMountPoints(new MountPoint
        {
            SourceVolume  = "fsx-vol",
            ContainerPath = "/mnt/fsx",
            ReadOnly      = false
        });

        // ── ALB + ECS Service ────────────────────────────────────────────────
        var albSg = new SecurityGroup(this, "AlbSg", new SecurityGroupProps
        {
            Vpc = vpc, Description = "ALB", AllowAllOutbound = true
        });
        albSg.AddIngressRule(Peer.AnyIpv4(), Port.Tcp(80), "HTTP");

        var alb = new ApplicationLoadBalancer(this, "Alb", new ApplicationLoadBalancerProps
        {
            Vpc = vpc, InternetFacing = true, SecurityGroup = albSg
        });

        var listener = alb.AddListener("Http", new BaseApplicationListenerProps { Port = 80 });

        var service = new Ec2Service(this, "ApiService", new Ec2ServiceProps
        {
            Cluster = cluster,
            TaskDefinition = taskDef,
            DesiredCount = 1
        });

        listener.AddTargets("ApiTarget", new AddApplicationTargetsProps
        {
            Port = 8080,
            Targets = [service],
            HealthCheck = new Elb.HealthCheck
            {
                Path = "/health",
                HealthyHttpCodes = "200"
            }
        });

        // ── Outputs ──────────────────────────────────────────────────────────
        new CfnOutput(this, "ApiUrl",        new CfnOutputProps { Value = $"http://{alb.LoadBalancerDnsName}" });
        new CfnOutput(this, "EcrRepo",       new CfnOutputProps { Value = repo.RepositoryUri });
        new CfnOutput(this, "FileSystemId",  new CfnOutputProps { Value = fileSystem.Ref, ExportName = "FsxOntapFileSystemId" });
        new CfnOutput(this, "SvmId",         new CfnOutputProps { Value = svm.Ref,        ExportName = "FsxOntapSvmId" });
        new CfnOutput(this, "VolumeId",      new CfnOutputProps { Value = volume.Ref,     ExportName = "FsxOntapVolumeId" });
    }
}
