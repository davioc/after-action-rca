# Deploying AfterAction to Azure

Phase 4 target: a public Container Apps deployment backed by Azure OpenAI for
embeddings and chat, with the sample corpus baked into the image.

All commands assume the Azure CLI (`az`) is installed and you are signed in
(`az login`). Replace the placeholder names (`afteraction-rg`,
`afteraction-env`, `afteraction-openai`, your registry) with yours.

## 1. Azure resources

```powershell
# Resource group (choose a region close to you)
az group create --name afteraction-rg --location eastus

# Container Apps environment
az provider register --namespace Microsoft.App --wait
az provider register --namespace Microsoft.OperationalInsights --wait
az managedenvironment create --resource-group afteraction-rg --name afteraction-env --environment afteraction-env

# Azure OpenAI resource, then two model deployments
az provider register --namespace Microsoft.CognitiveServices --wait
az cognitiveservices account create `
  --name afteraction-openai --resource-group afteraction-rg `
  --kind OpenAI --sku S0 --location eastus

az cognitiveservices account deployment create `
  --name afteraction-openai --resource-group afteraction-rg `
  --deployment-name gpt-4o-mini --model-name gpt-4o-mini --model-format OpenAI `
  --model-version 2024-07-18 --sku-capacity 10 --sku-name Standard

az cognitiveservices account deployment create `
  --name afteraction-openai --resource-group afteraction-rg `
  --deployment-name text-embedding-3-small --model-name text-embedding-3-small `
  --model-format OpenAI --sku-capacity 10 --sku-name Standard
```

## 2. Build and push the image

Container Registry is the simplest home for the image:

```powershell
az acr create --resource-group afteraction-rg --name afteractionacr --sku Basic
az acr login --name afteractionacr

docker build -t afteractionacr.azurecr.io/afteraction:latest .
docker push afteractionacr.azurecr.io/afteraction:latest
```

## 3. Deploy the web app

```powershell
az containerapp create `
  --name afteraction --resource-group afteraction-rg `
  --environment afteraction-env `
  --image afteractionacr.azurecr.io/afteraction:latest `
  --target-port 8080 --ingress external `
  --env AzureOpenAI__Endpoint="https://afteraction-openai.openai.azure.com/" `
        AzureOpenAI__ApiKey="<from: az cognitiveservices account keys list --name afteraction-openai --resource-group afteraction-rg --query key1 -o tsv>" `
        AzureOpenAI__ChatDeployment="gpt-4o-mini" `
        AzureOpenAI__EmbeddingDeployment="text-embedding-3-small" `
        AzureOpenAI__EmbeddingDimensions="1536" `
        AfterAction__AutoIngest="true"
```

`AfterAction__AutoIngest=true` matters: Container Apps has an ephemeral
filesystem, so the app ingests and embeds the corpus shipped in the image on
cold start when no database exists. The sample corpus is 14 sections, so this
takes seconds. For a real corpus, mount Azure Files at `/app/data` instead and
leave AutoIngest off.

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

## Configuration reference

| Variable | Default | Purpose |
|----------|---------|---------|
| `AzureOpenAI__Endpoint` | (none) | When set with an API key, switches to Azure providers; otherwise the offline stub/mock stays active |
| `AzureOpenAI__ApiKey` | (none) | Key for the Azure OpenAI resource |
| `AzureOpenAI__ChatDeployment` | `gpt-4o-mini` | Chat deployment name |
| `AzureOpenAI__EmbeddingDeployment` | `text-embedding-3-small` | Embedding deployment name |
| `AzureOpenAI__EmbeddingDimensions` | `1536` | Must match the embedding deployment's output size |
| `AfterAction__AutoIngest` | `false` | Build the database from the bundled corpus when none exists |
| `AfterAction__DbPath` | resolved | Override the SQLite database location |

## Known trade-offs (documented, not bugs)

- **Ephemeral database.** AutoIngest rebuilds on every cold start. Fine for the
  sample corpus; use an Azure Files volume mount for production data.
- **Azure AI Search is not in v1.** The roadmap lists it, but SQLite + cosine
  already satisfies the retrieval contract behind `SectionSearch`; swapping in
  Azure AI Search is a store-level change when corpus size demands it.