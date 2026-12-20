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
sections, so this takes seconds. Section 5 moves the store to the Azure SQL
Database free tier so the database, including documents added through the
ingest bridge, survives restarts.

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

## 5. Durable store: Azure SQL Database free tier (optional)

By default the store lives on the container's ephemeral disk, so documents
added through the ingest bridge vanish on restart. An Azure SQL Database on
the free tier makes the store durable at a zero baseline cost: each database
gets 100,000 vCore-seconds, 32 GB of data, and 32 GB of backup per month, and
when the free allowance is exhausted the database auto-pauses until the next
calendar month, so overage billing cannot happen. The app talks to SQL through
the same `ISectionStore` contract as SQLite; SQLite stays the local and
hermetic-test backend.

An earlier revision of this runbook mounted an Azure Files share for SQLite.
That approach is retired: SQLite on an SMB mount crash-looped at startup with
`SQLite Error 5: database is locked` on the first schema-creation connection,
even on a clean share with a single replica. The rollback is recorded in the
roadmap.

```powershell
# Some subscriptions need the SQL resource provider registered first
az provider register --namespace Microsoft.Sql --wait

# New-server creation is refused in some regions ("not accepting creation of new
# Windows Azure SQL Database servers"). eastus, eastus2, and westus refused for
# our subscription; centralus accepted. Pick a region that accepts for yours.
az sql server create `
  --name afteraction-sql-db --resource-group afteraction-rg --location centralus `
  --admin-user sqladmin --admin-password "<strong-password>"

# Allow Azure services (Container Apps included) and your dev machine
az sql server firewall-rule create `
  --resource-group afteraction-rg --server afteraction-sql-db `
  --name AllowAzureServices --start-ip-address 0.0.0.0 --end-ip-address 0.0.0.0
az sql server firewall-rule create `
  --resource-group afteraction-rg --server afteraction-sql-db `
  --name AllowDevIP --start-ip-address <your-ip> --end-ip-address <your-ip>

# Free-tier database: serverless General Purpose, free monthly allowance,
# auto-pause for the rest of the month when the allowance runs out
az sql db create `
  --resource-group afteraction-rg --server afteraction-sql-db --name afteraction `
  --edition GeneralPurpose --family Gen5 --capacity 2 `
  --compute-model Serverless --use-free-limit `
  --free-limit-exhaustion-behavior AutoPause
```

Give the app a managed identity, then create the matching SQL user. Run the
T-SQL over a connection authenticated with Microsoft Entra ID, for example
the portal query editor signed in as the server's Entra admin; create one
first with `az sql server ad-admin create` if the server has none. A SQL-auth
connection is rejected with Msg 33159, because only Entra-authenticated
connections can create external users. The user name must match the container
app name:

```powershell
az containerapp identity assign `
  --name afteraction --resource-group afteraction-rg --system-assigned
```

```sql
CREATE USER [afteraction] FROM EXTERNAL PROVIDER;
ALTER ROLE db_owner ADD MEMBER [afteraction];
```

`db_owner` is required because the app creates its schema on first use.

Point the app at the SQL store. The connection string uses managed-identity
auth, so no secret enters the environment:

```powershell
az containerapp update `
  --name afteraction --resource-group afteraction-rg `
  --set-env-vars `
    AfterAction__Store="azure-sql" `
    AfterAction__SqlServer__ConnectionString="Server=tcp:afteraction-sql-db.database.windows.net,1433;Database=afteraction;Authentication=Active Directory Managed Identity;Encrypt=True"
```

Notes:

- Cold start: the free-tier database pauses when idle and the first query after
  a pause pays the resume cost, on the order of seconds. With
  `AfterAction__AutoIngest=true` and an empty store, seeding runs during that
  cold start. The store absorbs the wake with three connect retries at 10
  seconds apart (unless the connection string supplies its own) and a 90-second
  command timeout, so a slow wake surfaces as latency, not a failed request.
- Free-allowance exhaustion auto-pauses the database until the next calendar
  month: the demo is down until then, but it is never billed. Watch monthly
  usage in the portal.
- Seeding triggers only on an empty store. For a clean re-seed after a corpus
  change, truncate `SectionEmbeddings` and then `Sections`.
- The gated integration tests in `tests/AfterAction.Core.Tests` read
  `AFTERACTION_SQL_TEST_CONNECTION` (SQL auth for local runs). When the
  variable is unset they skip, so the hermetic suite never touches the network.
- SQL server names are globally unique and a refused creation can reserve the
  name. If a retry says the name already exists in a region where nothing was
  created, pick a fresh name.

## Configuration reference

| Variable | Default | Purpose |
|----------|---------|---------|
| `AzureOpenAI__Endpoint` | (none) | When set with an API key, switches to Azure providers; otherwise the offline stub/mock stays active |
| `AzureOpenAI__ApiKey` | (none) | Key for the Azure OpenAI resource |
| `AzureOpenAI__ChatDeployment` | `gpt-4.1-mini` | Chat deployment name |
| `AzureOpenAI__EmbeddingDeployment` | `text-embedding-3-small` | Embedding deployment name |
| `AzureOpenAI__EmbeddingDimensions` | `1536` | Must match the embedding deployment's output size |
| `AfterAction__AutoIngest` | `false` | Seed the database from the bundled corpus when the store is empty |
| `AfterAction__DbPath` | resolved | Override the SQLite database location (ignored when the store is `azure-sql`) |
| `AfterAction__Store` | `sqlite` | Store backend: `sqlite` or `azure-sql`; any other value is rejected at startup |
| `AfterAction__SqlServer__ConnectionString` | (none) | Required when `AfterAction__Store=azure-sql`; use managed-identity auth in production so no secret enters the environment |
| `AfterAction__RateLimit__PermitLimit` | `60` | Requests allowed per client IP per window on `/api/v1/*`; `0` disables limiting |
| `AfterAction__RateLimit__WindowSeconds` | `60` | Length of the fixed rate-limit window |
| `AfterAction__IngestSecret` | (none) | Shared secret for `POST /api/v1/ingest`; the endpoint answers `503` until set |
| `AfterAction__IngestReplayWindowSeconds` | `300` | Clock skew allowed on ingest request timestamps |

## Known trade-offs (documented, not bugs)

- **Ephemeral database by default.** Without the section 5 store, AutoIngest
  rebuilds on every cold start. Fine for the sample corpus; configure the
  Azure SQL free tier for durable data.
- **Azure AI Search is not in v1.** The roadmap lists it, but SQLite + cosine
  already satisfies the retrieval contract behind `SectionSearch`; swapping in
  Azure AI Search is a store-level change when corpus size demands it.
- **Ephemeral ingest data without a store.** Documents added through the HMAC
  ingest bridge vanish on container restart unless the store is the section 5
  Azure SQL database; with it they survive.
- **Serverless resume latency.** The free-tier database pauses when idle and
  the first query after a pause pays the resume cost, on the order of seconds.
  Acceptable at demo scale; a provisioned SKU removes the pause at a monthly
  cost.
- **Free-allowance ceiling.** 100,000 vCore-seconds per month is plenty for
  demo traffic, and exhaustion auto-pauses the database for the rest of the
  calendar month instead of billing you.
- **Per-replica rate limiting.** The fixed-window limiter counts per replica,
  so with multiple Container Apps replicas the effective limit scales with the
  replica count. It is a runaway-client guard at v1 scale; a distributed
  limiter is the upgrade path if a global quota is ever required.