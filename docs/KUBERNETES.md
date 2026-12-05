# Running Shop on Kubernetes

Everything this repository builds runs on a Kubernetes cluster, from the same images and the same
configuration files the compose stack uses. This document says what is in `deploy/k8s`, how to bring
it up on a laptop-sized cluster, what differs from compose, and how the manifests are verified.

Compose stays the default: the gates in `docs/TESTING.md` describe the compose stack, and `AGENTS.md`
still says "everything must run locally in Docker". The cluster is a second way to run the same thing,
not a replacement, and nothing in `src/` knows which one it is in.

## 1. What runs where

One namespace, `shop`, the way compose has one network and one project: `kubectl delete namespace shop`
is `docker compose down -v`.

| compose service | Kubernetes object | note |
|---|---|---|
| `postgres` | StatefulSet + Service + PVC | `deploy/postgres/init/01-init.sh` runs on first boot |
| `redis` | Deployment + Service | no volume, as in compose |
| `rabbitmq` | StatefulSet + Service + PVC | management and Prometheus plugins |
| `keycloak` | Deployment + Service | `start-dev --import-realm`, realm from the ConfigMap |
| `core` | Deployment + Service | migrations as an init container |
| `payment`, `search`, `reco` | Deployment + Service each | own schema, own outbox |
| `bff-web`, `bff-mobile`, `gateway` | Deployment + Service each | the gateway is the edge |
| `storefront` | Deployment + Service | Next.js on 3000 |
| seed (`core -- seed`) | Job | once per cluster, not once per pod |
| `otel-collector`, `tempo`, `loki`, `prometheus`, `grafana`, `postgres-exporter` | component `obs` | PVCs for the four that keep state |
| `opensearch` | component `opensearch` | needs `vm.max_map_count` on the node |
| `ollama` | component `ai` | pulls the model on start, like the compose entrypoint |

## 2. The layout

```
deploy/k8s/
├── base/                    the always-on half: datastores, Keycloak, eight hosts, the seed Job
├── components/
│   ├── obs/                 collector, Tempo, Loki, Prometheus, Grafana, postgres-exporter
│   ├── opensearch/          the Search service's default backend
│   └── ai/                  Ollama and the embedding model
├── overlays/
│   ├── kind/                base + obs, images built into the node - what CI proves
│   └── full/                base + obs + opensearch + ai, for a cluster worth more than a laptop
└── kind-config.yaml         one node, the host's 30080 mapped to it
```

Components are what compose calls profiles: an overlay picks the parts it has room for. The `kind`
overlay runs Search against PostgreSQL (`Search__Backend=postgres`) and Recommendation with the
deterministic fake embedder, which is the minimal mode of `docs/INFRA.md` section 8 and what eight
gigabytes of CI runner can carry; `full` turns both around with one patch.

## 3. Two things that are not manifests

Everything else is a manifest, but two inputs cannot be, and pretending otherwise would have meant
duplicating them:

- **Credentials.** `scripts/k8s-secrets.sh` reads `deploy/.env` (git-ignored, from
  `.env.example`) and creates the `shop-secrets` Secret with the twenty credential keys. It copies
  those and nothing else: `deploy/.env` also carries the *host* wiring of infra mode (`Host=localhost`),
  and a pod that inherited that would look for PostgreSQL on its own loopback.
- **Files this repository already owns.** The realm, the PostgreSQL init script, the broker's
  `20-shop.conf`, the collector/scrape/dashboard configuration and the Ollama entrypoint are the same
  files compose mounts. `scripts/k8s-config.sh` turns each into a ConfigMap with `kubectl create
  configmap ... --from-file`, so there is one copy of each and a kustomize load restrictor never has to
  be switched off to read outside its own directory.

Both scripts are idempotent (`--dry-run=client -o yaml | kubectl apply -f -`), so editing a file and
re-running is the update path.

## 4. On a kind cluster

```bash
cp deploy/.env.example deploy/.env           # dev defaults, git-ignored
./scripts/k8s-up.sh --kind                   # create the cluster, build eight images, load, apply, wait
./scripts/k8s-verify.sh                      # storefront and the smoke test, through port-forwards
./scripts/k8s-down.sh --kind                 # namespace and cluster, volumes included
```

`k8s-up.sh` creates the kind cluster from `deploy/k8s/kind-config.yaml`, builds the images
(`scripts/k8s-images.sh`), loads them into the node, applies `deploy/k8s/overlays/kind` and then waits
the way `depends_on` would: the datastores first, then the seed Job, then every Deployment the overlay
created. The order is stated in one place instead of being implied by a compose file.

The gateway is reachable at `http://localhost:30080` through the NodePort that `kind-config.yaml` maps
into the host. Everything else is a port-forward, which is what `k8s-verify.sh` sets up:

```bash
kubectl --namespace shop port-forward svc/keycloak 8180:8080     # sign-in, tokens
kubectl --namespace shop port-forward svc/grafana 3001:3000      # dashboards (with the obs component)
kubectl --namespace shop port-forward svc/rabbitmq 15672:15672   # queues
```

## 5. On a real cluster

`deploy/k8s/overlays/full` is the whole stack. The images are tagged `shop/<name>:dev`; push them to a
registry and add `newName:` to each entry of the overlay's `images:` block (kustomize rewrites both
name and tag). Then:

```bash
kubectl create namespace shop
./scripts/k8s-config.sh                      # ConfigMaps from deploy/
./scripts/k8s-secrets.sh                     # Secret from deploy/.env
kubectl apply -k deploy/k8s/overlays/full
kubectl --namespace shop wait --for=condition=complete job/shop-seed --timeout=600s
```

Two values are about the outside world rather than the cluster, and both live in the `shop-config`
ConfigMap: `KC_HOSTNAME` and `Auth__ValidIssuer` (the issuer the browser and the tokens see). A real
deployment points them at the ingress host, e.g. `https://shop.example.com`, and needs a TLS
terminator in front of Keycloak - the same rule compose follows with its `localhost:8180`.

There is no Ingress and no TLS in this directory on purpose: what sits in front of a cluster is not a
property of this application, and every provider spells it differently.

## 6. What differs from compose

| compose | Kubernetes | why |
|---|---|---|
| `profiles:` | components and overlays | kustomize composes manifests; compose composes services |
| `healthcheck:` | readiness and liveness probes | the kubelet polls, and a failing liveness probe restarts the pod |
| `depends_on: condition: service_healthy` | `kubectl rollout status` in `k8s-up.sh` | ordering is a script step, not a graph the API server walks |
| migrations at host start | `migrate` as an init container of `core` | a pod is never ready against an unmigrated schema |
| seed on demand | `shop-seed` Job | once per cluster |
| `mem_limit:` | `resources.limits.memory` | same numbers; requests are added because the scheduler needs them |
| `restart: unless-stopped` | pod restart policy (the default, `Always`) | |
| named volumes | `volumeClaimTemplates` and PVCs | needs a default StorageClass |
| published `ports:` | Service ports, NodePort or port-forward | nothing outside the namespace needs 5101 or 5102 |

## 7. How it is verified

```bash
./scripts/check-k8s.sh
```

Renders both overlays with kustomize, validates every document with `kubeconform -strict` against a
pinned Kubernetes version, and then checks what no schema can: that every `$(NAME)` an env value
expands is produced by `shop-config` or the Secret, that every ConfigMap a pod mounts is one
`scripts/k8s-config.sh` creates, and that every `envFrom` reference exists
(`scripts/k8s-references.py`).

The fourth question is the one the cluster asked first, and it needs no cluster to answer
(`scripts/k8s-policy.py`, five seconds):

| Rule | What it refuses | Where it came from |
|---|---|---|
| a user | a pod with `runAsNonRoot` whose image declares no `USER` and whose pod names no `runAsUser`; the kubelet answers `CreateContainerConfigError` | the storefront pod, run 47069289474 |
| a budget | CPU *requests* totalling more than the node offers, less 400m for the cluster's own pods (`K8S_NODE_CPU` overrides the runner's 4 vCPU) | the `Pending` pods before `60494e8` |
| an order | a `Job` that holds database credentials and runs no `migrate` init container, so it races core's migration | `shop-seed` retrying twice, run 47069289474 |
| a start | a container built from this repository with a liveness probe and no `startupProbe`, which restarts a host that is still building its EF model | the restarting hosts before `60494e8` |

Each rule was checked against the revision that broke it: `git show 60494e8^:deploy/k8s/base/core.yaml`
fails the start rule, the pre-fix storefront and seed Job fail theirs, and `K8S_NODE_CPU=2` fails the
revision before `60494e8` on the budget (1720m requested against 1600m) while the current tree passes it
with 605m. What the budget cannot see is fragmentation: it compares a total against a node, and a
scheduler bins pods one by one, so the cluster run stays the only proof that a rollout fits.

`.github/workflows/k8s.yml` runs that check on every change to the manifests - the render job is seconds
and catches everything above, so a defect that needs no cluster never costs a cluster run - and then the
honest half:
a kind cluster on a runner, the images built and loaded, the overlay applied, the smoke test run
through the gateway, and the cluster deleted afterwards. It is not part of Gate A or Gate B - those
describe compose - but it is the only evidence that these manifests run.

Both jobs are green: [run 47071968857](https://github.com/thangma/microshop/actions/runs/47071968857)
rendered and validated both overlays in five seconds, and took the stack from eight images to a running
cluster, the smoke test and a teardown in seven minutes. Gate 10 is that run.

Getting there cost three red runs, and each one named something the manifests had wrong rather than
something the cluster did: pods left `Pending` because the sum of CPU *requests* was more than a
two-core node had, a liveness probe restarting hosts that were still building their EF model, a seed
Job racing core's migrations, and a storefront pod the kubelet refused because the image declares no
user and the pod asked it to be non-root. All four are fixed in `60494e8` and `50b197c`, and the
failures are why `scripts/k8s-up.sh` now dumps the pods and the events it found instead of a timeout.

## 8. When something is not right

- **`ImagePullBackOff` on `shop/*:dev`.** The images are built locally, not pushed. On kind use
  `./scripts/k8s-up.sh --kind` (or `KIND_CLUSTER=shop ./scripts/k8s-images.sh`) so they are loaded into
  the node; anywhere else, push them and add `newName:` to the overlay.
- **`postgres` in `CrashLoopBackOff` with a permission error on the data directory.** A volume that was
  initialised by a different image. `./scripts/k8s-down.sh` deletes the namespace and its claims; a
  clean start is the fix, as in compose (`docs/RUNBOOK.md`).
- **Every container 401s on a token the cluster issued.** `KC_HOSTNAME` and `Auth__ValidIssuer` do not
  match the URL the token was minted for; `docs/INFRA.md` section 5 explains the issuer rule.
- **OpenSearch starts and dies with `max virtual memory areas ... too low`.** The node needs
  `vm.max_map_count=262144`; `k8s-up.sh --kind` sets it on the node it creates.
- **A pod stays `Pending` with `unbound immediate PersistentVolumeClaims`.** No default StorageClass;
  kind has one, a bare cluster may not.
