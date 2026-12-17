# Implementation Plan: Lab #9 - Deploy Distributed Flower Delivery Application in Kubernetes

## Project Context

- **Workspace**: `d:\bstu\riot\FlowerDeliveryDistributedSystem`
- **Language**: C# (.NET 8.0)
- **Database**: PostgreSQL
- **Server Port**: 5000 (TCP)
- **Environment Variables**:
  - `FLOWER_DELIVERY_CONNECTION_STRING` - PostgreSQL connection string
  - `FLOWER_DELIVERY_SERVER_PORT` - Server TCP port
  - `APP_MODE` - New variable to add for Kubernetes detection

---

## Part 1: Prepare Environment and Deploy to Kubernetes

- [x] 1. Verify Kubernetes cluster availability.
      Run `kubectl cluster-info` and `kubectl get nodes` to confirm the cluster is running and accessible.
      Files: none
      Verify: `kubectl get nodes` returns at least one node with status "Ready".

- [x] 2. Build Docker image for the server application.
      Build from project root with tag `flower-server:1.0` using the existing Server/Dockerfile.
      Files: none (uses existing Server/Dockerfile)
      Verify: `docker images flower-server:1.0` shows the image.

- [x] 3. Create k8s directory for Kubernetes manifests.
      Create directory `k8s/` at project root to store all Kubernetes YAML files.
      Files: `k8s/` (directory)
      Verify: Directory exists.

- [x] 4. Create k8s/deployment.yaml for server deployment.
      Define Deployment resource with:
      - Name: `flower-server`
      - Replicas: 1
      - Image: `flower-server:1.0`
      - Container port: 5000
      - `imagePullPolicy: IfNotPresent`
      - Environment variables for PostgreSQL connection from compose.yaml
      Include explanatory comments in Russian.
      Files: `k8s/deployment.yaml`
      Verify: `kubectl apply -f k8s/deployment.yaml --dry-run=client` succeeds.

- [x] 5. Create k8s/service.yaml for server access.
      Define Service resource with:
      - Name: `flower-server`
      - Type: `ClusterIP`
      - Port: 5000, targetPort: 5000
      - Selector: `app: flower-server`
      Include explanatory comments in Russian.
      Files: `k8s/service.yaml`
      Verify: `kubectl apply -f k8s/service.yaml --dry-run=client` succeeds.

- [x] 6. Deploy PostgreSQL to Kubernetes (if not already running).
      Option A: Use existing PostgreSQL from Docker Compose (simpler for lab).
      Option B: Deploy PostgreSQL in Kubernetes with a separate deployment and service.
      Decision: Use Docker Compose PostgreSQL for simplicity, as it's already running and configured.
      Files: none (reuse existing compose.yaml PostgreSQL)
      Verify: `docker ps` shows `flower-postgres` container running.

- [x] 7. Apply deployment and service manifests.
      Run `kubectl apply -f k8s/deployment.yaml` and `kubectl apply -f k8s/service.yaml`.
      Files: none
      Verify: `kubectl get pods -l app=flower-server` shows Pod with status "Running".

- [x] 8. Study Pod logs.
      Run `kubectl logs <pod-name>` to examine server startup logs and verify database connection.
      Files: none
      Verify: Logs show "СЃРµСЂРІРµСЂ Р·Р°РїСѓС‰РµРЅ РЅР° РїРѕСЂС‚Сѓ 5000" or similar success message.

---

## Part 2: Organize Application Access

- [x] 9. Configure port-forward for server access.
      Run `kubectl port-forward service/flower-server 5000:5000` in background to access server from localhost.
      Files: none
      Verify: `kubectl get svc flower-server` shows the service, port-forward is active.

- [x] 10. Test client connection to Kubernetes-deployed server.
       Run the client application locally (not in Kubernetes) connecting to localhost:5000 via port-forward.
       Files: none
       Verify: Client shows menu and can connect to server.

- [x] 11. Execute at least 3 domain operations.
       Through the client menu, execute operations such as:
       1. CreateOrder (menu option 1)
       2. GetStock (menu option 6)
       3. GetOrders (menu option 14)
       Files: none
       Verify: All operations return successful responses from the Kubernetes-deployed server.

---

## Part 3: Scaling and Recovery

- [x] 12. Scale server deployment to 3 replicas.
       Run `kubectl scale deployment flower-server --replicas=3`.
       Files: none
       Verify: `kubectl get pods -l app=flower-server` shows 3 Pods with status "Running".

- [x] 13. Verify scaling status.
       Run `kubectl get deployments` and `kubectl get pods` to confirm 3/3 ready.
       Files: none
       Verify: `kubectl get deployment flower-server` shows 3/3 ready.

- [x] 14. Scale down to 2 replicas, then back to 3.
       Run `kubectl scale deployment flower-server --replicas=2`, verify 2 Pods.
       Then run `kubectl scale deployment flower-server --replicas=3`, verify 3 Pods.
       Files: none
       Verify: Pod count changes correctly in both directions.

- [x] 15. Delete one Pod and verify automatic recovery.
       Run `kubectl delete pod <pod-name>` for one of the server Pods.
       Observe Kubernetes automatically creating a replacement Pod.
       Files: none
       Verify: After deletion, a new Pod is created and the total returns to 3 running Pods.

---

## Part 4: Configuration, Diagnostics, Testing

- [x] 16. Add APP_MODE environment variable reading to Server code.
       Modify `Server/Program.cs` to read `APP_MODE` environment variable and log its value at startup.
       Add near the existing environment variable reads:
       ```csharp
       string? appMode = Environment.GetEnvironmentVariable("APP_MODE");
       Console.WriteLine($"APP_MODE: {appMode ?? "РЅРµ СѓРєР°Р·Р°РЅ"}");
       ```
       Files: `Server/Program.cs`
       Verify: Build succeeds with `dotnet build Server/Server.csproj`.

- [x] 17. Rebuild Docker image with updated code.
       Rebuild `flower-server:1.0` image with the APP_MODE changes.
       Files: none
       Verify: `docker build -t flower-server:1.0 -f Server/Dockerfile .` succeeds.

- [x] 18. Create k8s/configmap.yaml for APP_MODE configuration.
       Define ConfigMap with:
       - Name: `flower-server-config`
       - Data: `APP_MODE=kubernetes`
       Include explanatory comments in Russian.
       Files: `k8s/configmap.yaml`
       Verify: `kubectl apply -f k8s/configmap.yaml --dry-run=client` succeeds.

- [x] 19. Update deployment.yaml to use ConfigMap.
       Add `envFrom` or `valueFrom` to load APP_MODE from ConfigMap.
       Add `configMapRef` or `configMapKeyRef` to the container's env section.
       Files: `k8s/deployment.yaml`
       Verify: `kubectl apply -f k8s/deployment.yaml --dry-run=client` succeeds.

- [x] 20. Apply updated deployment and verify ConfigMap is used.
       Run `kubectl apply -f k8s/configmap.yaml` and `kubectl apply -f k8s/deployment.yaml`.
       Check logs for "APP_MODE: kubernetes".
       Files: none
       Verify: Pod logs show "APP_MODE: kubernetes".

- [x] 21. Create intentional error with wrong image name.
       Modify deployment.yaml to use invalid image name `flower-server:wrong-tag`.
       Apply and observe the error (ImagePullBackOff or ErrImagePull).
       Files: `k8s/deployment.yaml` (temporarily)
       Verify: `kubectl get pods` shows error status, `kubectl describe pod` shows error details.

- [x] 22. Diagnose and fix the error.
       Run `kubectl describe pod <pod-name>` and `kubectl logs <pod-name>` to diagnose.
       Fix the deployment.yaml back to `flower-server:1.0` and re-apply.
       Files: `k8s/deployment.yaml`
       Verify: Pod returns to "Running" status.

- [x] 23. Final testing - verify all functionality works.
       Re-run port-forward, test client operations, verify scaling and ConfigMap work.
       Files: none
       Verify: All operations return successful responses, Pod logs show APP_MODE.

---

## Part 5: Documentation

- [x] 24. Create lab report in docs/Р›Р°Р±РѕСЂР°С‚РѕСЂРЅР°СЏ_СЂР°Р±РѕС‚Р°_9.md.
       Document all steps performed with:
       - Screenshots of kubectl commands output
       - Explanation of Kubernetes concepts used
       - YAML file listings with comments
       - Results of scaling and recovery experiments
       - Analysis of the intentional error and fix
       - Comparison of Docker and Kubernetes capabilities
       Files: `docs/Р›Р°Р±РѕСЂР°С‚РѕСЂРЅР°СЏ_СЂР°Р±РѕС‚Р°_9.md`
       Verify: File exists with complete documentation.

---

## Summary of Files to Create/Modify

| File | Action | Description |
|------|--------|-------------|
| `k8s/deployment.yaml` | Create | Server Deployment manifest |
| `k8s/service.yaml` | Create | Server Service manifest |
| `k8s/configmap.yaml` | Create | ConfigMap for APP_MODE |
| `Server/Program.cs` | Modify | Add APP_MODE environment variable reading |
| `docs/Р›Р°Р±РѕСЂР°С‚РѕСЂРЅР°СЏ_СЂР°Р±РѕС‚Р°_9.md` | Create | Lab report documentation |

## Notes

1. PostgreSQL will run via Docker Compose (already configured), not in Kubernetes, to simplify the lab setup.
2. The client will run locally, connecting via `kubectl port-forward` to the Kubernetes-deployed server.
3. All YAML manifests include explanatory comments in Russian per lab requirements.
4. The APP_MODE feature demonstrates ConfigMap usage - a key Kubernetes configuration concept.
