# Kubernetes example

This optional deployment is separate from Aspire. It includes readable per-host Deployments, Services, PVCs and one TLS Ingress, rendered by Kustomize (built into kubectl). MAUI stays a native client and is not deployed as a container. Nothing is deployed or pushed by generating the solution.

## 1. Configure the environment

- Use an isolated namespace and a cluster with an Ingress controller, a default dynamic storage class for PVCs, and access to your application image registry. Select an `ingressClassName` in `ingress.yaml` if required. The Ingress controller must support WebSocket upgrades and SSE streaming without buffering; set suitable connection and idle timeouts.
- Replace `api.gapi.example.test`, `storage.gapi.example.test` and, for WASM, `app.gapi.example.test` in the YAML with your own host names. Keep the matching HTTPS/WSS URLs and AllowedHosts lists consistent. Without WASM, the generated FrontendUrl is IsApp_SoNoCors (native clients); set it to the actual HTTPS browser origin if deploying a browser frontend separately.
- Provide valid DNS records and a certificate covering those host names. Create the TLS Secret `gapi-ingress-tls` in your isolated namespace using your certificate manager or your private certificate files. Ingress terminates TLS; API/storage Services are ClusterIP-only, and the trusted ingress is assumed to manage forwarded headers. Do not expose the internal broker, Fabric dashboard, database or API container port directly.
- A single-replica PostgreSQL deployment persists app/auth data, and the Storage API persists its SQLite database to a separate PVC. Fabric also persists its bus database when included. The sample is not a high-availability database setup. Back up these volumes, use controlled schema migrations for evolving production databases, and review access policies/storage sizing before using it with real data.

Create an explicit namespace (replace the example namespace with yours):

```powershell
$namespace = 'gapi-dev'
kubectl create namespace $namespace
```

Create a private env file **outside the solution** named `database.env`, with entries matching the following keys (replace the placeholders, not actual credentials):

```text
password=REPLACE_WITH_A_STRONG_PASSWORD
connectionString=Host=gapi-postgres;Database=gapi;Username=gapi;Password=REPLACE_WITH_THE_SAME_PASSWORD
```

```powershell
kubectl -n $namespace create secret generic gapi-database --from-env-file=/path/to/private/database.env
```

The example PostgreSQL host service is `gapi-postgres`. To use an existing database, remove the `database.yaml` resource from kustomization.yaml, and use your actual connection string; don't provision another database. Do not include production credentials in your image or commit them to Git.

### Service bus and backplane

Fabric (if selected for either role) runs in the namespace with internal ports 18758 (AutoBus) and 18757 (backplane). The application adds no other broker infrastructure automatically. When RabbitMQ, Redis or Azure Service Bus is selected, provision that broker separately (managed service or another Kubernetes workload). Supply the selected connection strings in a separate private env file and create the Secret `gapi-brokers`:

```text
serviceBusConnection=Provider=RabbitMQ;amqps://YOUR_CONFIGURED_BROKER
backplaneConnection=Provider=Redis;YOUR_CONFIGURED_REDIS_ENDPOINT
```

These are illustrative shapes only; replace each with your actual selected provider and valid connection string. Omit an entry for a role set to None or Fabric; do not create the Secret at all if neither role needs it. See the gAPI provider documentation for supported connection syntax, including TLS. Backplane cluster names default here to the pod's namespace; ensure unique names when multiple independent clusters share a broker. Omit the Cluster= prefix from the backplane connection string, or use exactly the same value as BackplaneClusterName (the namespace by default). A conflicting prefix is rejected by gAPI.

```powershell
kubectl -n $namespace create secret generic gapi-brokers --from-env-file=/path/to/private/brokers.env
```

## 2. Build images

Run from the solution root with Docker available:

```powershell
./Docker/Build-Images.ps1
```

This only builds local `gapi-*:local` images, using the Dockerfile beside each generated deployable project. For a remote cluster use your authenticated registry and an explicit immutable release tag:

```powershell
./Docker/Build-Images.ps1 -Registry registry.example.com/my-team -Tag 1.0.0 -Push
```

Replace the corresponding image references in the generated YAML (or configure Kustomize image substitutions). Configure imagePullSecrets for a private registry. For a local cluster, load the images into the nodes' container runtime as appropriate. Do not use a remote registry example literally.

## 3. Render, inspect and apply

Render locally first; this does not contact the Kubernetes cluster:

```powershell
kubectl kustomize Kubernetes
```

Review all resources, contexts, namespaces and credentials. Only when ready:

```powershell
kubectl config current-context
kubectl --namespace $namespace apply -k Kubernetes
kubectl --namespace $namespace get pods,services,pvc,ingress
```

API and Storage expose `/health`; worker readiness is not an HTTP probe because Weather has no HTTP listener. Fabric's dashboard is private; for diagnostics, explicitly port-forward its HTTP Service while authorized. API uses initial schema creation for this sample (set InitializeDatabase=false and use managed migrations before scaling the API). If changing the WASM ConfigMap, restart its Deployment to remount the file and ensure clients refresh appsettings.json.
