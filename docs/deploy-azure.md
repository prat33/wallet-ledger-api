# Deploying to Azure

> This setup costs money. To host the project for free, see [deploy-free.md](deploy-free.md).

The API, worker and dashboard run on **Azure Container Apps**, with **Azure Database for
PostgreSQL Flexible Server** for the ledger. Everything is described in
[`infra/main.bicep`](../infra/main.bicep) and deployed by the manual workflow
[`.github/workflows/deploy.yml`](../.github/workflows/deploy.yml).

```
GitHub Actions ──OIDC──▶ Azure resource group
  build images ─▶ ghcr.io      ├─ Log Analytics           (container logs, Serilog JSON)
  provision infra              ├─ Virtual network
  migrate database (bundle)    ├─ Container Apps environment
  roll out apps                │    ├─ wallet-api       public HTTPS, 1–3 replicas, health probes
                               │    ├─ wallet-worker    outbox, notifications, payouts
                               │    ├─ wallet-fakebank  internal
                               │    ├─ wallet-rabbitmq  internal TCP
                               │    └─ wallet-redis     internal TCP
                               └─ PostgreSQL Flexible Server (B1ms)
```

## How a deployment runs

1. **Images:** the API (with the dashboard built in), worker and fake bank are built and pushed to
   GitHub Container Registry, tagged with the commit SHA.
2. **Infrastructure:** the Bicep template runs with `deployApps=false`. That creates or updates the
   network, Container Apps environment and PostgreSQL, and never touches running apps.
3. **Migrations:** an EF Core *migration bundle* (a self-contained executable) applies pending
   migrations. The workflow opens the database firewall to its own IP for this step only, then
   closes it again. Running migrations here, not on app start, means replicas never race to
   migrate, and new code only starts once its schema exists.
4. **Apps:** the template runs again with `deployApps=true` and the new image tag. Container Apps
   rolls out a new revision and only sends it traffic once `/health/ready` passes.
5. **Check:** the workflow waits for `/health/ready` on the public URL.

The workflow signs in to Azure with **OpenID Connect**: GitHub issues a short-lived token that
Azure trusts for this repository only. No Azure password or key is stored in GitHub.

## One-time setup

You need an Azure subscription (the free account works) and the
[Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli). The commands below are bash.
Run them in Azure Cloud Shell or Git Bash after `az login`.

### 1. Resource group

```bash
az group create --name wallet-ledger --location centralindia
```

### 2. An identity GitHub can use (OIDC)

```bash
app=$(az ad app create --display-name wallet-ledger-deploy --query appId -o tsv)
az ad sp create --id "$app"

# Allow only this repository's "azure" environment to sign in as it.
az ad app federated-credential create --id "$app" --parameters '{
  "name": "github-azure-environment",
  "issuer": "https://token.actions.githubusercontent.com",
  "subject": "repo:prat33/wallet-ledger-api:environment:azure",
  "audiences": ["api://AzureADTokenExchange"]
}'

# Contributor on this resource group only, not the whole subscription.
az role assignment create --assignee "$app" --role Contributor \
  --scope "$(az group show --name wallet-ledger --query id -o tsv)"

echo "AZURE_CLIENT_ID=$app"
echo "AZURE_TENANT_ID=$(az account show --query tenantId -o tsv)"
echo "AZURE_SUBSCRIPTION_ID=$(az account show --query id -o tsv)"
```

### 3. GitHub settings

In the repository, go to **Settings → Environments → New environment** and name it `azure`.
Then add:

| Kind | Name | Value |
|---|---|---|
| Secret | `AZURE_CLIENT_ID` | from step 2 |
| Secret | `AZURE_TENANT_ID` | from step 2 |
| Secret | `AZURE_SUBSCRIPTION_ID` | from step 2 |
| Secret | `POSTGRES_ADMIN_PASSWORD` | a strong password, 12+ characters |
| Secret | `JWT_SIGNING_KEY` | 32+ random characters, e.g. `openssl rand -base64 48` |
| Variable | `AZURE_RESOURCE_GROUP` | `wallet-ledger` |

Put the variable on the repository (**Settings → Secrets and variables → Actions → Variables**),
or on the environment.

### 4. Let Azure pull the images

GitHub Container Registry packages start out private. Pick one option:

- **Make them public** (simplest; the code is public anyway). After the first workflow run, open
  each `wallet-ledger-*` package under your GitHub profile's *Packages* tab, go to
  *Package settings*, and set *Change visibility* to **Public**.
- **Keep them private:** create a classic personal access token with only `read:packages`, then
  add secrets `GHCR_USERNAME` (your GitHub username) and `GHCR_TOKEN` (the token).

The first run pushes the images and may then fail to pull them. Change the visibility and run it again.

### 5. Deploy

Go to **Actions → Deploy to Azure → Run workflow**. The run summary shows the app's URL. Open it
to use the dashboard.

## Cost and clean-up

Even at low traffic this costs roughly **US$40–110 a month** at list prices. Most of it is the five
always-on container apps (each keeps at least one replica), plus about $16 for PostgreSQL B1ms,
which is free for the first 12 months on a new Azure account. A new account's starting credit
covers the first month. Check the Azure pricing calculator for your region. Delete everything when you're done:

```bash
az group delete --name wallet-ledger --yes
```

## Known simplifications

- **RabbitMQ and Redis run as containers without persistent storage.** That's fine for a demo: the
  outbox in PostgreSQL is the durable copy of events, and PostgreSQL also holds the real
  idempotency records. Production would use managed services, such as Azure Cache for Redis and
  Azure Service Bus or a managed RabbitMQ.
- **PostgreSQL accepts connections from Azure services** (the `0.0.0.0` firewall rule), protected
  by the password and TLS. A stricter setup would use private networking and managed identities.
- **There are no refresh tokens.** Access tokens last an hour, and then the dashboard asks you to
  sign in again.
