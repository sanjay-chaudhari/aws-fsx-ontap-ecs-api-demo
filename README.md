# FSx for NetApp ONTAP Demo

A REST API (.NET 10) deployed on ECS EC2 that performs file operations directly on an Amazon FSx for NetApp ONTAP volume.

## Architecture

![Architecture](assets/architecture.drawio.png)

The client sends HTTP requests to an internet-facing **Application Load Balancer** (port 80). The ALB routes traffic to an **ECS EC2 task** running the .NET 10 API in a private subnet. The EC2 host mounts the **FSx ONTAP NFS volume** at `/mnt/fsx` on startup via user data, and the container accesses it through a bind mount — so all file I/O goes directly to the FSx volume. The container image is pulled from **Amazon ECR** at deploy time. A **NAT Gateway** provides outbound internet access for the private subnet.

## Project Structure

```
fsx-ontap/
├── .gitignore
├── README.md
├── infra/                        # CDK stack (C#) — all AWS infrastructure
│   ├── cdk.json
│   └── src/
│       ├── Infra/
│       │   ├── InfraStack.cs     # VPC, FSx, ECS, ALB, ECR
│       │   ├── Program.cs        # CDK app entry point
│       │   └── Infra.csproj
│       └── Infra.Tests/
│           ├── InfraStackTests.cs  # CDK assertion tests (no AWS calls)
│           └── Infra.Tests.csproj
└── demo/
    ├── FsxOntapApi/              # ASP.NET Core minimal API (.NET 10)
    │   ├── Program.cs            # 5 API endpoints
    │   ├── FileService.cs        # IFileService + disk implementation
    │   ├── Dockerfile            # Multi-stage Linux build
    │   └── FsxOntapApi.csproj
    └── FsxOntapApi.Tests/
        ├── FileApiTests.cs       # API integration tests (in-memory, no AWS calls)
        └── FsxOntapApi.Tests.csproj
```

## Infrastructure (CDK Stack)

| Resource | Config |
|---|---|
| VPC | 2 AZs, public + private subnets, NAT Gateway |
| FSx ONTAP | Single-AZ, 1 TiB SSD, 128 MB/s throughput |
| SVM | `demo-svm`, UNIX security style |
| Volume | `demo_vol`, 10 GiB, junction `/demo_vol` |
| ECR | `fsx-ontap-api` repository |
| ECS Cluster | EC2 launch type, `t3.small`, Amazon Linux 2023 |
| ALB | Internet-facing, port 80, open to all |
| Security | ECS in private subnet, only reachable via ALB |

The EC2 instance mounts the FSx NFS volume at `/mnt/fsx` via user data on startup. The ECS container bind-mounts `/mnt/fsx` from the host — all file I/O goes directly to FSx ONTAP.

## API Endpoints

| Method | Endpoint | Description |
|---|---|---|
| `GET` | `/health` | Health check + mount path |
| `GET` | `/files` | List all files on the volume |
| `GET` | `/files/{name}` | Read a file |
| `POST` | `/files/{name}` | Write a file (body = content) |
| `DELETE` | `/files/{name}` | Delete a file |

## Prerequisites

- AWS CLI configured (`aws configure`)
- Node.js + CDK CLI (`npm install -g aws-cdk`)
- .NET 10 SDK
- Docker Desktop
- CDK bootstrapped: `cdk bootstrap`

## Deployment

> ⚠️ **IMPORTANT — Do Step 1 before Step 2.**
> If you run `cdk deploy` before pushing the Docker image, ECS will fail with:
> `CannotPullImageManifestError: manifest unknown: Requested image not found`
> The ECR repo is created empty by CDK. The image **must exist in ECR** before ECS can start the container.
>
> If you already deployed and hit this error, push the image then force a redeployment:
> ```bash
> # Push image (see Step 1)
> # Then force ECS to retry:
> CLUSTER=$(aws ecs list-clusters --query "clusterArns[?contains(@,'FsxOntap')]" --output text --region us-east-1)
> SERVICE=$(aws ecs list-services --cluster $CLUSTER --query "serviceArns[0]" --output text --region us-east-1)
> aws ecs update-service --cluster $CLUSTER --service $SERVICE --force-new-deployment --region us-east-1
> ```

### Step 1 — Build and push Docker image

```bash
ACCOUNT=$(aws sts get-caller-identity --query Account --output text)
REGION=us-east-1
ECR=$ACCOUNT.dkr.ecr.$REGION.amazonaws.com/fsx-ontap-api

# Login to ECR
aws ecr get-login-password --region $REGION | \
  docker login --username AWS --password-stdin $ACCOUNT.dkr.ecr.$REGION.amazonaws.com

# Build for linux/amd64 (ECS EC2 target)
cd demo/FsxOntapApi
docker build --platform linux/amd64 -t $ECR:latest .
docker push $ECR:latest
```

> ⚠️ Build and push BEFORE `cdk deploy` to avoid ECS `CannotPullImageManifestError`.

### Step 2 — Deploy infrastructure

```bash
cd infra
cdk deploy --require-approval never
```

> ⏱️ FSx ONTAP takes **20–30 minutes** to provision. Monitor progress:

```bash
# Watch stack status
aws cloudformation describe-stacks --stack-name FsxOntapDemoStack \
  --query "Stacks[0].StackStatus" --output text --region us-east-1

# See which resource is still in progress
aws cloudformation list-stack-resources --stack-name FsxOntapDemoStack \
  --query "StackResourceSummaries[?ResourceStatus=='CREATE_IN_PROGRESS'].{Resource:LogicalResourceId,Type:ResourceType}" \
  --region us-east-1
```

### Step 3 — Get the API URL

```bash
aws cloudformation describe-stacks --stack-name FsxOntapDemoStack \
  --query "Stacks[0].Outputs[?OutputKey=='ApiUrl'].OutputValue" \
  --output text --region us-east-1
```

## Testing the API

```bash
API=http://<alb-dns-from-output>

# Health check
curl $API/health
# {"status":"healthy","mountPath":"/mnt/fsx"}

# Write a file
curl -X POST $API/files/hello.txt -d "Hello from FSx ONTAP!"

# List files
curl $API/files
# ["hello.txt"]

# Read a file
curl $API/files/hello.txt
# "Hello from FSx ONTAP!"

# Delete a file
curl -X DELETE $API/files/hello.txt -w "HTTP %{http_code}"
# HTTP 204

# Confirm deletion
curl $API/files
# []
```

## Verify Files Directly on FSx Volume (via SSM)

Confirm files are physically on the FSx volume (not just in the container):

```bash
# Get ECS EC2 instance ID
INSTANCE=$(aws ec2 describe-instances \
  --filters "Name=tag:Name,Values=FsxOntapDemoStack/Cluster/Capacity" \
  --query "Reservations[0].Instances[0].InstanceId" --output text --region us-east-1)

# Send command to list files on the FSx mount
CMD_ID=$(aws ssm send-command \
  --document-name "AWS-RunShellScript" \
  --instance-ids $INSTANCE \
  --parameters '{"commands":["mountpoint /mnt/fsx && ls -lh /mnt/fsx"]}' \
  --query "Command.CommandId" --output text --region us-east-1)

# Get output (wait ~5 seconds)
sleep 5
aws ssm get-command-invocation \
  --command-id $CMD_ID \
  --instance-id $INSTANCE \
  --query "StandardOutputContent" --output text --region us-east-1
```

## Running Tests

```bash
# CDK stack tests (no AWS calls, uses CDK Assertions)
cd infra/src/Infra.Tests && dotnet test

# API tests (no AWS calls, in-memory file service)
cd demo/FsxOntapApi.Tests && dotnet test
```

## Re-deploying After Code Changes

```bash
# Rebuild and push new image
docker build --platform linux/amd64 -t $ECR:latest demo/FsxOntapApi/
docker push $ECR:latest

# Force ECS to pull new image
CLUSTER=$(aws ecs list-clusters --query "clusterArns[?contains(@,'FsxOntap')]" --output text --region us-east-1)
SERVICE=$(aws ecs list-services --cluster $CLUSTER --query "serviceArns[0]" --output text --region us-east-1)
aws ecs update-service --cluster $CLUSTER --service $SERVICE --force-new-deployment --region us-east-1
```


## Cleanup

```bash
cd infra && cdk destroy
```
