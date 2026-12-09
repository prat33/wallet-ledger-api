// Wallet & Ledger API on Azure Container Apps.
//
// One resource group holds everything:
//   - Log Analytics, where container logs (Serilog JSON on stdout) are collected and queried
//   - a virtual network, because RabbitMQ and Redis need TCP ingress, which Container Apps only
//     offers inside a custom network
//   - a Container Apps environment with five apps: api (public HTTPS), worker, fakebank,
//     rabbitmq and redis (internal only)
//   - Azure Database for PostgreSQL Flexible Server (the ledger, the one stateful dependency)
//
// The deploy workflow runs this twice: first with deployApps=false to create the shared
// infrastructure, then (after applying database migrations) with deployApps=true.

targetScope = 'resourceGroup'

@description('Azure region. Defaults to the resource group\'s region.')
param location string = resourceGroup().location

@description('Short prefix for resource names.')
@maxLength(12)
param namePrefix string = 'wallet'

@description('Create or update the container apps. False creates only the shared infrastructure.')
param deployApps bool = true

@description('Image repository prefix, e.g. ghcr.io/<owner>/wallet-ledger. Images are <prefix>-api, -worker and -fakebank.')
param imagePrefix string = ''

@description('Image tag to deploy (the git commit SHA in the deploy workflow).')
param imageTag string = 'latest'

@description('Registry login, only needed while the images are private.')
param registryServer string = 'ghcr.io'
param registryUsername string = ''
@secure()
param registryPassword string = ''

param postgresAdminLogin string = 'walletadmin'
@secure()
@minLength(12)
param postgresAdminPassword string

@description('HMAC key for signing access tokens, at least 32 characters.')
@secure()
@minLength(32)
param jwtSigningKey string

@description('Password for the internal RabbitMQ. A new random one per deployment unless given.')
@secure()
param rabbitPassword string = newGuid()

var suffix = uniqueString(resourceGroup().id)
var names = {
  logs: '${namePrefix}-logs-${suffix}'
  vnet: '${namePrefix}-vnet'
  environment: '${namePrefix}-env'
  postgres: '${namePrefix}-pg-${suffix}'
  api: '${namePrefix}-api'
  worker: '${namePrefix}-worker'
  fakebank: '${namePrefix}-fakebank'
  rabbitmq: '${namePrefix}-rabbitmq'
  redis: '${namePrefix}-redis'
}

// ---------------------------------------------------------------------------------------------
// Shared infrastructure
// ---------------------------------------------------------------------------------------------

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: names.logs
  location: location
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
  }
}

resource vnet 'Microsoft.Network/virtualNetworks@2024-05-01' = {
  name: names.vnet
  location: location
  properties: {
    addressSpace: { addressPrefixes: ['10.40.0.0/16'] }
    subnets: [
      {
        name: 'container-apps'
        properties: {
          addressPrefix: '10.40.0.0/23'
          delegations: [
            {
              name: 'container-apps'
              properties: { serviceName: 'Microsoft.App/environments' }
            }
          ]
        }
      }
    ]
  }
}

resource environment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: names.environment
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
    vnetConfiguration: {
      infrastructureSubnetId: vnet.properties.subnets[0].id
      internal: false
    }
    workloadProfiles: [
      { name: 'Consumption', workloadProfileType: 'Consumption' }
    ]
  }
}

resource postgres 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {
  name: names.postgres
  location: location
  sku: { name: 'Standard_B1ms', tier: 'Burstable' }
  properties: {
    version: '16'
    administratorLogin: postgresAdminLogin
    administratorLoginPassword: postgresAdminPassword
    storage: { storageSizeGB: 32 }
    backup: { backupRetentionDays: 7, geoRedundantBackup: 'Disabled' }
    highAvailability: { mode: 'Disabled' }
    network: { publicNetworkAccess: 'Enabled' }
  }
}

resource database 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2024-08-01' = {
  parent: postgres
  name: 'wallet'
  properties: { charset: 'UTF8', collation: 'en_US.utf8' }
}

// 0.0.0.0 is Azure's convention for "services running in Azure", which includes Container Apps.
// The deploy workflow adds a temporary rule for its own IP while it applies migrations.
resource allowAzure 'Microsoft.DBforPostgreSQL/flexibleServers/firewallRules@2024-08-01' = {
  parent: postgres
  name: 'AllowAzureServices'
  properties: { startIpAddress: '0.0.0.0', endIpAddress: '0.0.0.0' }
}

// ---------------------------------------------------------------------------------------------
// Container apps
// ---------------------------------------------------------------------------------------------

var databaseConnection = 'Host=${postgres.properties.fullyQualifiedDomainName};Database=wallet;Username=${postgresAdminLogin};Password=${postgresAdminPassword};SSL Mode=Require;Maximum Pool Size=20'
var rabbitConnection = 'amqp://wallet:${rabbitPassword}@${names.rabbitmq}:5672'
var redisConnection = '${names.redis}:6379'

var registries = empty(registryUsername)
  ? []
  : [{ server: registryServer, username: registryUsername, passwordSecretRef: 'registry-password' }]
var registrySecrets = empty(registryUsername) ? [] : [{ name: 'registry-password', value: registryPassword }]

var appSecrets = concat(registrySecrets, [
  { name: 'db-connection', value: databaseConnection }
  { name: 'rabbit-connection', value: rabbitConnection }
])

// Settings both the API and the worker need. Secrets are referenced, never inlined.
var sharedEnv = [
  { name: 'ConnectionStrings__Wallet', secretRef: 'db-connection' }
  { name: 'ConnectionStrings__Redis', value: redisConnection }
  { name: 'RabbitMq__ConnectionString', secretRef: 'rabbit-connection' }
]

// RabbitMQ and Redis run as containers to keep this demo cheap. They keep no durable storage:
// a restart loses queued messages (the outbox in PostgreSQL is the durable copy of events) and
// cached responses (PostgreSQL holds the real idempotency records). Production would use managed
// services, e.g. Azure Cache for Redis and a managed RabbitMQ or Azure Service Bus.
resource rabbitmq 'Microsoft.App/containerApps@2024-03-01' = if (deployApps) {
  name: names.rabbitmq
  location: location
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      secrets: [{ name: 'rabbit-password', value: rabbitPassword }]
      ingress: { external: false, transport: 'tcp', targetPort: 5672, exposedPort: 5672 }
    }
    template: {
      containers: [
        {
          name: 'rabbitmq'
          image: 'rabbitmq:4-alpine'
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: [
            { name: 'RABBITMQ_DEFAULT_USER', value: 'wallet' }
            { name: 'RABBITMQ_DEFAULT_PASS', secretRef: 'rabbit-password' }
          ]
        }
      ]
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
}

resource redis 'Microsoft.App/containerApps@2024-03-01' = if (deployApps) {
  name: names.redis
  location: location
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      ingress: { external: false, transport: 'tcp', targetPort: 6379, exposedPort: 6379 }
    }
    template: {
      containers: [
        {
          name: 'redis'
          image: 'redis:7-alpine'
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
        }
      ]
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
}

resource fakebank 'Microsoft.App/containerApps@2024-03-01' = if (deployApps) {
  name: names.fakebank
  location: location
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      secrets: registrySecrets
      registries: registries
      ingress: { external: false, targetPort: 8080, transport: 'http' }
    }
    template: {
      containers: [
        {
          name: 'fakebank'
          image: '${imagePrefix}-fakebank:${imageTag}'
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [{ name: 'FakeBank__TransientFailureRate', value: '0.2' }]
        }
      ]
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
}

resource api 'Microsoft.App/containerApps@2024-03-01' = if (deployApps) {
  name: names.api
  location: location
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      secrets: concat(appSecrets, [{ name: 'jwt-signing-key', value: jwtSigningKey }])
      registries: registries
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto' // HTTP/1.1 and WebSockets (SignalR)
        allowInsecure: false
      }
    }
    template: {
      containers: [
        {
          name: 'api'
          image: '${imagePrefix}-api:${imageTag}'
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: concat(sharedEnv, [
            { name: 'Jwt__SigningKey', secretRef: 'jwt-signing-key' }
            // Migrations run as a release step in the deploy workflow, not on app start.
            { name: 'Database__MigrateOnStartup', value: 'false' }
          ])
          probes: [
            {
              type: 'Liveness'
              httpGet: { path: '/health/live', port: 8080 }
              periodSeconds: 10
            }
            {
              type: 'Readiness'
              httpGet: { path: '/health/ready', port: 8080 }
              periodSeconds: 10
              failureThreshold: 3
            }
          ]
        }
      ]
      // Several API replicas are safe: idempotency and concurrency live in PostgreSQL, rate limits
      // in Redis, and every replica gets every event for its SignalR clients.
      scale: {
        minReplicas: 1
        maxReplicas: 3
        rules: [{ name: 'http', http: { metadata: { concurrentRequests: '50' } } }]
      }
    }
  }
  dependsOn: [rabbitmq, redis]
}

resource worker 'Microsoft.App/containerApps@2024-03-01' = if (deployApps) {
  name: names.worker
  location: location
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      secrets: appSecrets
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'worker'
          image: '${imagePrefix}-worker:${imageTag}'
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: concat(sharedEnv, [{ name: 'PayoutProvider__BaseUrl', value: 'http://${names.fakebank}' }])
        }
      ]
      // One is enough for a demo; more would be safe (SKIP LOCKED batches, leased payouts).
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
  dependsOn: [rabbitmq, redis, fakebank]
}

output postgresServerName string = postgres.name
output postgresHost string = postgres.properties.fullyQualifiedDomainName
output apiUrl string = deployApps ? 'https://${api!.properties.configuration.ingress.fqdn}' : ''
