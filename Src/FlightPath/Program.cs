using System.CommandLine;
using System.CommandLine.Builder;
using System.CommandLine.Parsing;

namespace FlightPath;

public static class Program
{
    public static int Main(string[] args)
    {
        var root = new RootCommand("FlightPath: A CLI for working with deployment snapshots");
        
        // ------------------------------------------------------------
        // REVERSE-ENGINEER
        // ------------------------------------------------------------

        var reverseEngineerCmd = new Command("reverse-engineer", "Generate Flight Plan files from observations");

        var reverseEngineerPlanCmd = new Command("plan", "Reverse-engineer a flightplan.yaml from a deployment snapshot");
        ReverseEngineerPlanCommand.Configure(reverseEngineerPlanCmd);

        reverseEngineerCmd.AddCommand(reverseEngineerPlanCmd);

        // ------------------------------------------------------------
        // SNAPSHOT
        // ------------------------------------------------------------
        var snapshotCmd = new Command("snapshot", "Generate deployment snapshots from various sources");

        // SNAPSHOT > OCTOPUS
        var snapshotOctopusCmd = new Command("octopus", "Generate a deployment snapshot from an Octopus Deploy server");
        SnapshotOctopusCommand.Configure(snapshotOctopusCmd);
 
        // SNAPSHOT > MACHINE
        var snapshotMachineCmd = new Command("machine", "Generate a deployment snapshot from installed services on this machine");
        SnapshotMachineCommand.Configure(snapshotMachineCmd);
 
        // SNAPSHOT > OPENAPI
        var snapshotOpenApiCmd = new Command("openapi", "Generate an OpenAPI snapshot by downloading an OpenAPI specification");
        SnapshotOpenApiCommand.Configure(snapshotOpenApiCmd);

        // SNAPSHOT > KUBERNETES
        var snapshotKubernetesCmd = new Command("kubernetes", "Generate a deployment snapshot from a Kubernetes cluster");
        SnapshotKubernetesCommand.Configure(snapshotKubernetesCmd);

        // SNAPSHOT > JENKINS
        var snapshotJenkinsCmd = new Command("jenkins", "Generate a deployment snapshot from Jenkins build metadata");
        SnapshotJenkinsCommand.Configure(snapshotJenkinsCmd);

        // SNAPSHOT > GITHUB DEPLOYMENTS
        var snapshotGitHubDeploymentsCmd = new Command("github-deployments", "Generate a deployment snapshot from GitHub Deployments API");
        SnapshotGitHubDeploymentsCommand.Configure(snapshotGitHubDeploymentsCmd);

        snapshotCmd.AddCommand(snapshotOctopusCmd);
        snapshotCmd.AddCommand(snapshotMachineCmd);
        snapshotCmd.AddCommand(snapshotOpenApiCmd);
        snapshotCmd.AddCommand(snapshotKubernetesCmd);
        snapshotCmd.AddCommand(snapshotJenkinsCmd);
        snapshotCmd.AddCommand(snapshotGitHubDeploymentsCmd);

        // ------------------------------------------------------------
        // DIFF
        // ------------------------------------------------------------

        var diffCmd = new Command("diff", "Compare and analyze differences");

        // DIFF > SNAPSHOTS
        var diffSnapshotsCmd = new Command("snapshots", "Compare two deployment snapshots and generate a diff");
        DiffSnapshotsCommand.Configure(diffSnapshotsCmd);

        diffCmd.AddCommand(diffSnapshotsCmd);

        // ------------------------------------------------------------
        // VALIDATE
        // ------------------------------------------------------------

        var validateCmd = new Command("validate", "Validate snapshot files");

        // VALIDATE > SNAPSHOT
        var validateSnapshotCmd = new Command("snapshot", "Validate a deployment snapshot JSON file");
        ValidateSnapshotCommand.Configure(validateSnapshotCmd);

        validateCmd.AddCommand(validateSnapshotCmd);

        // ------------------------------------------------------------
        // Wire up
        // ------------------------------------------------------------
        root.AddCommand(reverseEngineerCmd);
        //root.AddCommand(reportCmd);
        root.AddCommand(diffCmd);
        root.AddCommand(snapshotCmd);
        root.AddCommand(validateCmd);

        var parser = new CommandLineBuilder(root)
            .UseDefaults()
            .UseVersionOption()
            .Build();

        return parser.Invoke(args);
    }
}