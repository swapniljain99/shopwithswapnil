# Kubernetes deployment

This deployment runs the storefront, a separate product-catalog API, PostgreSQL with a persistent volume, and an Azure Application Routing Ingress. The API initializes its product table and sample records on first start.

## Prerequisites

- An AKS cluster with the Application Routing add-on enabled and a default (or explicitly configured) StorageClass.
- Docker and `kubectl`.
- For a custom hostname, a DNS record pointing to the Ingress address (or a local hosts-file entry for development).

## Build and publish images

Build and push the storefront image referenced by `k8s/deployment.yaml`, then build and push the product API image referenced by `k8s/product-catalog.yaml`. For example, use your own registry and version tag:

```sh
docker build -f dockerfile -t <registry>/shopwithswapnil:<tag> .
docker push <registry>/shopwithswapnil:<tag>
docker build -f ProductCatalog.Api/Dockerfile -t <registry>/product-catalog:<tag> ProductCatalog.Api
docker push <registry>/product-catalog:<tag>
```

Update the image references in `k8s/deployment.yaml` and `k8s/product-catalog.yaml` before applying them.

## Create credentials and apply manifests

Keep credentials out of source control. Generate strong credentials and create the Kubernetes Secret in the target cluster before deploying the workloads:

```sh
kubectl create namespace shopwithswapnil
kubectl -n shopwithswapnil create secret generic shopwithswapnil-secrets \
  --from-literal=postgres-db='shopwithswapnil' \
  --from-literal=postgres-username='<database-username>' \
  --from-literal=postgres-password='<long-random-database-password>' \
  --from-literal=product-admin-api-key='<long-random-api-key>'
kubectl apply -f k8s/postgres.yaml
kubectl apply -f k8s/deployment.yaml -f k8s/service.yaml
kubectl apply -f k8s/product-catalog.yaml
kubectl apply -f k8s/ingress.yaml
```

Use a secret manager or an encrypted-secret workflow for production rather than entering secrets into shell history. The PostgreSQL StatefulSet requests a 5 GiB persistent volume; confirm your cluster has a suitable StorageClass and configure backups before production use. Configure TLS on the Ingress for production traffic.

## Product API

All endpoints are routed by Ingress. The current manifest has no host rule, so it accepts requests for any host reaching the Ingress controller. Add your domain under `spec.rules[].host` and configure DNS/TLS for production.

| Method | Path | Purpose | Access |
| --- | --- | --- | --- |
| GET | `/api/products` | List active products; supports `category`, `search`, `page`, and `pageSize` | Public |
| GET | `/api/products/{id}` | Read a product by UUID | Public |
| POST | `/api/products` | Create product | `X-Admin-Api-Key` required |
| PUT | `/api/products/{id}` | Update product | `X-Admin-Api-Key` required |
| DELETE | `/api/products/{id}` | Delete product | `X-Admin-Api-Key` required |
| GET | `/health` | Database readiness/liveness check | Internal |
| GET | `/openapi/v1.json` | OpenAPI document | Public |

Product records include SKU, name, description, category, price/currency, optional image URL, stock quantity, active state, and UTC timestamps. Sample shoe, electronics, and home products are inserted when the database is empty.