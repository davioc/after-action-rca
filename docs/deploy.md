# Deploying AfterAction to Azure

This runbook walks through deploying your own copy of AfterAction to Azure: a
public Container Apps app backed by Azure OpenAI for embeddings and chat, with
the sample corpus baked into the image.

All commands assume the Azure CLI (`az`) is installed and you are signed in
(`az login`). Replace the placeholder names (`afteraction-rg`,
`afteraction-env`, `afteraction-openai`) with yours.

## 1. Azure resources

```powershell
# Resource group (choose a region close to you)
az group create --name afteraction-rg --location eastus

# Container Apps environment
az provider register --namespace Microsoft.App --wait
az provider register --namespace Microsoft.OperationalInsights --wait
az containerapp env create --resource-group afteraction-rg --name afteraction-env --location eastus

# Azure OpenAI resource, then two model deployments
az provider register --namespace Microsoft.CognitiveServices --wait
az cognitiveservices account create `
  --name afteraction-openai --resource-group afteraction-rg `
  --kind OpenAI --sku S0 --location eastus

az cognitiveservices account deployment create `
  --name afteraction-openai --resource-group afteraction-rg `
  --deployment-name gpt-4.1-mini --model-name gpt-4.1-mini --model-format OpenAI `
  --model-version 2025-04-14 --sku-capacity 10 --sku-name Standard

az cognitiveservices account deployment create `
  --name afteraction-openai --resource-group afteraction-rg `
  --deployment-name text-embedding-3-small --model-name text-embedding-3-small `
  --model-format OpenAI --sku-capacity 10 --sku-name Standard
```

## 2. Build and push the image

GitHub Container Registry (ghcr.io) is free for this use case, unlike ACR
Basic (~$5/month). Create a personal access token with `write:packages`
permission first (GitHub → Settings → Developer settings → Personal access
tokens), then:

```powershell
docker login ghcr.io -u <your-github-username>    # password: the PAT from above

docker build -t afteraction:latest .
docker tag afteraction:latest ghcr.io/<your-github-username>/after-action-rca:latest
docker push ghcr.io/<your-github-username>/after-action-rca:latest
```

Make the package public (GitHub → profile → Packages → after-action-rca →
Package settings → Change visibility) so Container Apps can pull without
credentials. The image contains no secrets. If you keep it private instead,
add `--registry-server ghcr.io --registry-username <your-github-username>
--registry-password <PAT>` to the create command below.

## 3. Deploy the web app

```powershell
az containerapp create `
  --name afteraction --resource-group afteraction-rg `
  --environment afteraction-env `
  --image ghcr.io/<your-github-username>/after-action-rca:latest `
  --target-port 8080 --ingress external `
  --env-vars AzureOpenAI__Endpoint="https://afteraction-openai.openai.azure.com/" `
        AzureOpenAI__ApiKey="<from: az cognitiveservices account keys list --name afteraction-openai --resource-group afteraction-rg --query key1 -o tsv>" `
        AzureOpenAI__ChatDeployment="gpt-4.1-mini" `
        AzureOpenAI__EmbeddingDeployment="text-embedding-3-small" `
        AzureOpenAI__EmbeddingDimensions="1536" `
        AfterAction__AutoIngest="true"
```

`AfterAction__AutoIngest=true` matters: Container Apps has an ephemeral
filesystem by default, so the app ingests and embeds the corpus shipped in the
image on cold start when the database store is empty. The sample corpus is 14
sections, so this takes seconds. Section 5 mounts Azure Files so the database,
including documents added through the ingest bridge, survives restarts.

## 4. Verify

```powershell
$url = "$(az containerapp show --name afteraction --resource-group afteraction-rg --query properties.configuration.ingress.fqdn -o tsv)"

Invoke-RestMethod -Method Post -Uri "https://$url/api/v1/search" `
  -ContentType "application/json" -Body '{"query":"pool exhaustion","topK":3}'

Invoke-RestMethod -Method Post -Uri "https://$url/api/v1/ask" `
  -ContentType "application/json" -Body '{"question":"what caused the pool exhaustion?"}'
```

The `provider` field in responses should read `azure-openai`, confirming the
swap from the offline stub/mock happened purely through configuration.

## 5. Persistent corpus storage (optional)

By default the database lives on the container's ephemeral disk, so documents
added through the ingest bridge vanish on restart. Mounting an Azure Files
share makes the database durable: the seeded corpus and every ingested document
survive cold starts, restarts, and redeploys. At corpus scale the share costs
cents per month.

SQLite on a network share wants single-writer discipline, so pin the app to one
replica. Scale-to-zero still works with `--min-replicas 0`.

```powershell
# Storage account and classic file share
az storage account create `
  --name afteractionst --resource-group afteraction-rg --location eastus `
  --sku Standard_LRS --kind StorageV2
$accountKey = az storage account keys list `
  --account-name afteractionst --resource-group afteraction-rg --query key1 -o tsv
az storage share create `
  --name afteraction-data --account-name afteractionst --account-key $accountKey

# Attach the share to the environment (account-key auth; managed identity is the
# hardened alternative, see the storage-mounts docs)
az containerapp env storage set `
  --name afteraction-env --resource-group afteraction-rg `
  --storage-name afteraction-share --storage-type AzureFile `
  --azure-file-account-name afteractionst `
  --azure-file-account-key $accountKey `
  --azure-file-share-name afteraction-data `
  --access-mode ReadWrite
```

The CLI has no flags for volume mounts, so export the app spec, merge the block
below into `properties.template` (keep the image and existing env entries
already in the file), and update from the file:

```powershell
az containerapp show -n afteraction -g afteraction-rg -o yaml > app.yaml
az containerapp update -n afteraction -g afteraction-rg --yaml app.yaml
```

```yaml
properties:
  template:
    scale:
      minReplicas: 0
      maxReplicas: 1
    volumes:
    - name: afteraction-data
      storageType: AzureFile
      storageName: afteraction-share
    containers:
    - name: afteraction
      env:
      - name: AfterAction__DbPath
        value: /app/data/afteraction.db
      volumeMounts:
      - volumeName: afteraction-data
        mountPath: /app/data
```

Notes:

- With the mount in place, AutoIngest seeds the bundled corpus once on the first
  cold start, when the store is empty, then leaves the database alone. Image
  updates that ship a new bundled corpus do not re-seed an existing database;
  wipe the share or the database file if you want a clean re-seed.
- SQLite on SMB supports rollback-journal locking but not WAL, and network
  shares make concurrent writers risky. One replica keeps one writer. If
  concurrency ever becomes real, the upgrade path is a Postgres store behind
  the same retrieval contract.
- Managed identity authentication for the share (environment identity plus the
  Storage File Data SMB MI Admin role) keeps the account key out of the
  environment storage definition; the account-key mode used above remains
  supported.

## Configuration reference

| Variable | Default | Purpose |
|----------|---------|---------|
| `AzureOpenAI__Endpoint` | (none) | When set with an API key, switches to Azure providers; otherwise the offline stub/mock stays active |
| `AzureOpenAI__ApiKey` | (none) | Key for the Azure OpenAI resource |
| `AzureOpenAI__ChatDeployment` | `gpt-4.1-mini` | Chat deployment name |
| `AzureOpenAI__EmbeddingDeployment` | `text-embedding-3-small` | Embedding deployment name |
| `AzureOpenAI__EmbeddingDimensions` | `1536` | Must match the embedding deployment's output size |
| `AfterAction__AutoIngest` | `false` | Seed the database from the bundled corpus when the store is empty |
| `AfterAction__DbPath` | resolved | Override the SQLite database location |
| `AfterAction__RateLimit__PermitLimit` | `60` | Requests allowed per client IP per window on `/api/v1/*`; `0` disables limiting |
| `AfterAction__RateLimit__WindowSeconds` | `60` | Length of the fixed rate-limit window |
| `AfterAction__IngestSecret` | (none) | Shared secret for `POST /api/v1/ingest`; the endpoint answers `503` until set |
| `AfterAction__IngestReplayWindowSeconds` | `300` | Clock skew allowed on ingest request timestamps |

## Known trade-offs (documented, not bugs)

- **Ephemeral database by default.** Without the section 5 mount, AutoIngest
  rebuilds on every cold start. Fine for the sample corpus; mount Azure Files
  for durable data.
- **Azure AI Search is not in v1.** The roadmap lists it, but SQLite + cosine
  already satisfies the retrieval contract behind `SectionSearch`; swapping in
  Azure AI Search is a store-level change when corpus size demands it.
- **Ephemeral ingest data without a mount.** Documents added through the HMAC
  ingest bridge vanish on container restart unless the database lives on the
  section 5 persistent mount; with the mount they survive.
- **Single-writer discipline on the mount.** SQLite on Azure Files wants one
  writer, so pin `--max-replicas 1`. A Postgres store behind the same retrieval
  contract is the upgrade path if concurrency ever becomes real.
- **Per-replica rate limiting.** The fixed-window limiter counts per replica,
  so with multiple Container Apps replicas the effective limit scales with the
  replica count. It is a runaway-client guard at v1 scale; a distributed
  limiter is the upgrade path if a global quota is ever required.