# FlightPath

A command-line tool for capturing, comparing, and reverse-engineering deployment snapshots from various platforms.

** NOTE: This project is in early development and subject to change. The API and features have not been fully tested and may evolve as we gather feedback and iterate on the design. Please reach out if you're interested in contributing or have suggestions! **

## Overview

FlightPath helps you observe and document your deployment infrastructure by capturing snapshots from multiple sources including Octopus Deploy, Kubernetes, Jenkins, GitHub Deployments, and more. It can then compare these snapshots, validate them, and even reverse-engineer Flight Plan configurations from observed deployments.

## Features

- **Multi-Source Snapshot Capture**: Generate deployment snapshots from:
  - Octopus Deploy servers
  - Kubernetes clusters
  - Jenkins builds
  - GitHub Deployments API
  - Local machine services
  - OpenAPI specifications

- **Snapshot Comparison**: Compare snapshots to identify changes in deployments, versions, and configurations

- **Reverse Engineering**: Generate Flight Plan YAML files from observed deployment snapshots

- **Validation**: Validate snapshot JSON files against the expected schema

## Installation

### Prerequisites

- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or later

### Build from Source

```bash
git clone https://github.com/FlightSystems/FlightPath.git
cd FlightPath/Src/FlightPath
dotnet build
```

### Run

```bash
dotnet run -- [command] [options]
```

## Usage

### Snapshot Commands

Generate deployment snapshots from various sources:

#### Octopus Deploy

```bash
flightpath snapshot octopus --server <url> --api-key <key> --space <space> --environment <env> -o snapshot.json
```

#### Kubernetes

```bash
flightpath snapshot kubernetes --context <context> --namespace <namespace> -o snapshot.json
```

#### Jenkins

```bash
flightpath snapshot jenkins --build-url <url> -o snapshot.json
```

#### GitHub Deployments

```bash
flightpath snapshot github-deployments --owner <owner> --repo <repo> --token <token> -o snapshot.json
```

#### Local Machine

```bash
flightpath snapshot machine -o snapshot.json
```

#### OpenAPI

```bash
flightpath snapshot openapi --url <openapi-spec-url> -o snapshot.json
```

### Diff Commands

Compare two deployment snapshots:

```bash
flightpath diff snapshots base.json target.json -o diff.json
```

Without the `-o` option, displays a textual report:

```bash
flightpath diff snapshots base.json target.json
```

### Reverse Engineer Commands

Generate Flight Plan configuration from a deployment snapshot:

```bash
flightpath reverse-engineer plan snapshot.json -o flightplan.yaml
```

Or generate a complete publish-ready directory structure:

```bash
flightpath reverse-engineer plan snapshot.json --out-dir ./output --name "MyApp" --description "My Application"
```

### Validate Commands

Validate a deployment snapshot JSON file:

```bash
flightpath validate snapshot snapshot.json
```

## Snapshot Format

Deployment snapshots are JSON files that capture the state of deployed services across environments. They include:

- Environment identifiers
- Service information (ID, version, deployment details)
- Deployment metadata (who deployed, when, where)
- Evidence (build URLs, commit hashes, job names, etc.)

### Example Snapshot

```json
{
  "apiVersion": "v1",
  "kind": "DeploymentSnapshot",
  "generatedAt": "2026-02-11T12:00:00Z",
  "source": "octopus",
  "environments": [
    {
      "environmentId": "production",
      "services": [
        {
          "serviceId": "my-api",
          "version": "1.2.3",
          "deployedAt": "2026-02-10T14:30:00Z",
          "deployedBy": {
            "type": "user",
            "id": "john.doe@example.com",
            "displayName": "John Doe"
          },
          "evidence": {
            "buildUrl": "https://jenkins.example.com/job/my-api/123",
            "commit": "abc123def"
          }
        }
      ]
    }
  ]
}
```

## Command Reference

### Global Options

- `--help`: Display help information
- `--version`: Display version information

### Snapshot Command

Generate deployment snapshots from various sources.

**Subcommands:**
- `octopus`: Capture from Octopus Deploy
- `kubernetes`: Capture from Kubernetes cluster
- `jenkins`: Capture from Jenkins build
- `github-deployments`: Capture from GitHub Deployments API
- `machine`: Capture from local machine services
- `openapi`: Capture OpenAPI specification

### Diff Command

Compare and analyze differences between snapshots.

**Subcommands:**
- `snapshots`: Compare two deployment snapshots

**Options:**
- `base`: Base/original snapshot file
- `target`: Target/comparison snapshot file
- `-o, --out <file>`: Output diff as JSON (optional, defaults to textual report)
- `--overwrite`: Overwrite output file if it exists

### Reverse-Engineer Command

Generate Flight Plan files from observations.

**Subcommands:**
- `plan`: Reverse-engineer a flightplan.yaml from a deployment snapshot

**Options:**
- `snapshot`: Input deployment snapshot JSON file
- `-o, --out <file>`: Output flightplan.yaml file (defaults to stdout)
- `--out-dir <directory>`: Output directory for complete publish-ready structure
- `--name <name>`: Application name for the generated flightplan
- `--description <desc>`: Application description
- `--overwrite`: Overwrite output files if they exist

### Validate Command

Validate snapshot files.

**Subcommands:**
- `snapshot`: Validate a deployment snapshot JSON file

**Arguments:**
- `snapshot`: Deployment snapshot JSON file to validate

## Integration with Flight Plan

FlightPath is designed to work alongside the Flight Plan ecosystem:

1. **Capture**: Use FlightPath to snapshot your current deployments
2. **Reverse-Engineer**: Generate Flight Plan YAML from snapshots
3. **Manage**: Use Flight Plan to manage and version your deployment configurations
4. **Compare**: Use FlightPath to diff snapshots and track changes over time

## Development

### Project Structure

```
FlightPath/
├── Src/
│   └── FlightPath/
│       ├── Commands/           # Command implementations
│       ├── Models/             # Data models
│       ├── Program.cs          # CLI entry point
│       └── FlightPath.csproj
└── README.md
```

### Dependencies

- **System.CommandLine**: Modern command-line parsing
- **Octopus.Client**: Octopus Deploy API client
- **FlightPlan.Core**: Shared Flight Plan models and utilities

## License

[License information to be added]

## Contributing

Contributions are welcome! Please feel free to submit issues or pull requests.

## Related Projects

- [FlightPlan](https://github.com/FlightSystems/FlightPlan): Architecture Inteligence
- [FlightPlan-Samples](https://github.com/FlightSystems/FlightPlan-Samples): Example Flight Plan configurations
