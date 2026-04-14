using Amazon.CDK;

namespace Infra;

sealed class Program
{
    public static void Main(string[] args)
    {
        var app = new App();
        new InfraStack(app, "FsxOntapDemoStack", new StackProps
        {
            Description = "FSx for NetApp ONTAP demo stack"
        });
        app.Synth();
    }
}
