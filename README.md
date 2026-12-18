# Leandro.Facematch.Flow

Extração enxuta do fluxo de facematch dos projetos originais `Leandro.Antifraude` (OcrService) e `Leandro.Antifraude.Ocr.Facematch.Lambda`:

```
Cliente -> Api -> (S3 / Redis) -> API Gateway -> Lambda -> Rekognition
```

Sem regras de fornecedor (Unico/PROA/CAF), sem Mongo, sem onboarding. Só: receber imagem(ns) em base64 e/ou bucket, checar o bucket, enviar ao gateway → Lambda → Rekognition. Nada nos projetos originais foi alterado.

## Sumário

1. [Estrutura](#estrutura)
2. [Pré-requisitos](#pré-requisitos)
3. [Como executar](#como-executar)
   - [A) Docker Compose (recomendado, sem AWS)](#a-docker-compose-recomendado-sem-aws)
   - [B) Sem Docker (dotnet run)](#b-sem-docker-dotnet-run)
   - [C) Com AWS real](#c-com-aws-real)
   - [Testes de unidade](#testes-de-unidade)
4. [Exemplos de uso](#exemplos-de-uso)
5. [Configuração](#configuração)
6. [Problemas comuns](#problemas-comuns)
7. Referência: [Diagrama](#diagrama) · [Variações](#variações-o-que-a-api-monta-e-o-que-a-lambda-envia-ao-rekognition) · [Selfie base e cache](#selfie-base-da-pessoa-apiselfies) · [Modos de entrada](#modos-de-entrada-combináveis-por-lado) · [Respostas](#respostas)
8. [Mapeamento com o original](#mapeamento-com-o-original)

## Estrutura

```
Leandro.Facematch.sln
docker-compose.yml                  # ambiente local completo
Dockerfile.api / Dockerfile.gateway
src/Leandro.Facematch.Api           # POST /api/facematch/compare + /api/selfies (cadastrar, existe, remover) + cache Redis
src/Leandro.Facematch.Lambda        # Lambda (proxy do API Gateway) -> Rekognition DetectFaces + CompareFaces
src/Leandro.Facematch.LocalGateway  # simula API Gateway + Lambda localmente (executa o código REAL da Lambda)
tests/Leandro.Facematch.Tests       # testes de unidade (xUnit + Moq), 89 testes
docs/requests.http                  # exemplos de chamadas (VS Code REST Client / Rider)
```

## Pré-requisitos

| Para | Precisa de |
|---|---|
| Docker Compose (A) | Docker Desktop (ou Docker Engine + Compose v2), portas livres: `5080`, `5081`, `6379`, `9090` |
| dotnet run / testes (B) | .NET SDK 8 ou superior (o projeto mira `net8.0`) |
| AWS real (C) | Conta AWS, bucket S3, Rekognition habilitado na região, credenciais (`aws configure`/variáveis de ambiente) |

## Como executar

### A) Docker Compose (recomendado, sem AWS)

Sobe 4 containers: Api, gateway local (Lambda real), Redis e S3 mock. Não precisa de conta AWS.

```bash
cd Leandro.Facematch.Flow
docker compose up -d --build     # primeira vez demora (build das imagens)
docker compose ps                # api, gateway, redis, s3 devem estar "Up"
```

| Serviço | URL / porta | Observação |
|---|---|---|
| Api | http://localhost:5080/swagger | endpoints da solução |
| Gateway local | http://localhost:5081/health | `POST /rekognition` (equivale ao API Gateway + Lambda) |
| S3 mock (adobe/s3mock) | http://localhost:9090 | bucket `leandro-facematch-dev` criado na subida |
| Redis | localhost:6379 | cache de existência de selfie |

O que cada peça é no ambiente local:

| Peça | Local | Produção |
|---|---|---|
| Api | container `api` | Api |
| S3 | adobe/s3mock | S3 |
| Cache | Redis | Redis |
| API Gateway + Lambda | `LocalGateway`: `POST /rekognition` chama a `Function` **real** da Lambda | API Gateway + Lambda |
| Rekognition | **falso** (determinístico) | Rekognition |

Rekognition falso (serve para testar o fluxo, **não reconhece rosto de verdade**):
- `DetectFaces`: 1 face se a imagem for JPEG/PNG (magic bytes), senão 0 faces.
- `CompareFaces`: bytes idênticos ⇒ similarity 99.9 (match); bytes diferentes ⇒ 55 (sem match).

Comandos úteis:

```bash
docker compose logs -f api            # logs da Api (ou gateway / redis / s3)
docker compose up -d --build api      # recompila e reinicia só a Api após mudar código
docker compose exec redis redis-cli --scan --pattern '*'   # ver chaves do cache
docker compose exec redis redis-cli FLUSHALL               # limpar cache
docker compose down                   # derruba e remove containers e rede
```

Obs.: o S3 mock guarda os arquivos em memória/temporário do container; ao dar `down` as selfies cadastradas somem.

### B) Sem Docker (dotnet run)

Compilar tudo:

```bash
dotnet build Leandro.Facematch.sln
```

Gateway local + Api em dois terminais (cache em memória, sem Redis):

```bash
# terminal 1: gateway local (Lambda real + Rekognition falso)
ASPNETCORE_URLS=http://localhost:5181 dotnet run --project src/Leandro.Facematch.LocalGateway

# terminal 2: Api apontando para o gateway local
ASPNETCORE_URLS=http://localhost:5180 \
ApiGateway__BaseUrl=http://localhost:5181 \
Redis__ConnectionString= \
dotnet run --project src/Leandro.Facematch.Api
# Swagger: http://localhost:5180/swagger
```

Sem S3, só funcionam os modos **base64 × base64**. Para os modos com bucket, suba também um S3 compatível (ex.: `docker compose up -d s3`) e acrescente à Api e ao gateway:

```bash
# Api
AWS__S3ServiceUrl=http://localhost:9090 AWS__AccessKey=test AWS__SecretKey=test Facematch__BucketName=leandro-facematch-dev
# Gateway local
S3_SERVICE_URL=http://localhost:9090 S3_ACCESS_KEY=test S3_SECRET_KEY=test
```

Redis opcional: `docker compose up -d redis` e use `Redis__ConnectionString=localhost:6379` na Api.

### C) Com AWS real

**Api na sua máquina falando com S3 e gateway reais** (credenciais da AWS no ambiente/perfil):

1. Ajuste `src/Leandro.Facematch.Api/appsettings.json` (ou use variáveis de ambiente `Facematch__BucketName`, `ApiGateway__BaseUrl`, `AWS__Region`):
   - `Facematch.BucketName`: seu bucket
   - `ApiGateway.BaseUrl`: URL do seu API Gateway
   - `AWS.Region`: região
2. Não defina `AWS:S3ServiceUrl` (isso é só para S3 mock).
3. `dotnet run --project src/Leandro.Facematch.Api`

**Rekognition real no gateway local** (sem publicar a Lambda):

```bash
REKOGNITION_MODE=aws AWS_ACCESS_KEY_ID=... AWS_SECRET_ACCESS_KEY=... AWS_REGION=sa-east-1 \
docker compose up -d --build gateway
```

Nesse modo o Rekognition lê as keys direto do **S3 real**: com o S3 mock só funcionam os modos base64. Para bucket+key, aponte Api e gateway para um bucket AWS.

**Publicar a Lambda:**

```bash
cd src/Leandro.Facematch.Lambda
dotnet tool install -g Amazon.Lambda.Tools     # uma vez
dotnet lambda deploy-function
# handler: Leandro.Facematch.Lambda::Leandro.Facematch.Lambda.Function::FunctionHandler
# runtime dotnet8, 512 MB, timeout 30 s (ver aws-lambda-tools-defaults.json)
```

Permissões e integração:
- Role da Lambda: `rekognition:DetectFaces`, `rekognition:CompareFaces`, `s3:GetObject` no bucket.
- API Gateway: rota `POST /rekognition` com integração **proxy** para a Lambda.
- Credenciais da Api: `s3:GetObject`, `s3:PutObject`, `s3:DeleteObject` no bucket.

### Testes de unidade

```bash
dotnet test Leandro.Facematch.sln     # 89 testes, sem AWS/Redis/Docker
```

Cobrem: validação da Lambda, `Function` (422/200/500, base64 e S3), `FacematchService` (todas as combinações), `SelfieService`, `S3ImageStore` (cache e fallback) e `ApiGatewayClient`.

## Exemplos de uso

Os exemplos abaixo usam a Api do Docker Compose (`localhost:5080`). Para `dotnet run` troque a porta (ex.: `5180`). Também há exemplos prontos em `docs/requests.http`.

```bash
H=localhost:5080
B64=$(base64 -i foto.jpg)          # no Linux: base64 -w0 foto.jpg
J='content-type: application/json'

# 1) cadastrar a selfie base da pessoa (201; 409 se já existe, use "overwrite": true)
curl -X PUT $H/api/selfies/12345678900 -H "$J" -d "{\"base64\":\"$B64\"}"

# 2) verificar se existe (usa cache Redis; ?noCache=true consulta o S3)
curl $H/api/selfies/12345678900/exists

# 3) comparar: selfie base (bucket) x nova selfie (base64)
curl -X POST $H/api/facematch/compare -H "$J" \
  -d "{\"documento\":\"12345678900\",\"target\":{\"base64\":\"$B64\"}}"

# 4) comparar dois base64
curl -X POST $H/api/facematch/compare -H "$J" \
  -d "{\"source\":{\"base64\":\"$B64\"},\"target\":{\"base64\":\"$B64\"}}"

# 5) comparar dois objetos do bucket
curl -X POST $H/api/facematch/compare -H "$J" \
  -d '{"source":{"imageKey":"fotosBase/12345678900.jpg"},"target":{"imageKey":"fotosComparar/x.jpg"}}'

# 6) base64 sobe para o S3 e o gateway recebe só as keys
curl -X POST $H/api/facematch/compare -H "$J" \
  -d "{\"documento\":\"12345678900\",\"target\":{\"base64\":\"$B64\"},\"uploadBase64ToS3\":true}"

# 7) remover a selfie base (200; 404 se não existe) e invalidar cache
curl -X DELETE $H/api/selfies/12345678900
```

Resposta de sucesso do compare:

```json
{ "success": true, "message": "", "similarity": 99.9, "confidence": 99.5, "elapsedMilliseconds": 7 }
```

Sem match: `{"success":false,"message":"Nenhuma face correspondente encontrada na imagem de destino."}`.
Selfie base inexistente: HTTP 404 `Source: objeto não encontrado em s3://bucket/fotosBase/{documento}.jpg.`

Formato do request do compare:

```json
{
  "source": { "base64": null, "bucketName": null, "imageKey": null },
  "target": { "base64": "...", "bucketName": null, "imageKey": null },
  "documento": "12345678900",
  "uploadBase64ToS3": false,
  "minSimilarity": 90,
  "minConfidence": 90
}
```

Cada lado (`source`/`target`) é **base64 OU bucket+key**. `documento` sem `source` ⇒ source = `fotosBase/{documento}.jpg`. Detalhes em [Modos de entrada](#modos-de-entrada-combináveis-por-lado).

## Configuração

Arquivo `src/Leandro.Facematch.Api/appsettings.json`. Qualquer chave pode ser sobrescrita por variável de ambiente com `__` no lugar de `:` (ex.: `Redis__ConnectionString`).

| Chave | Padrão | Descrição |
|---|---|---|
| `Facematch:BucketName` | `leandro-facematch-dev` | bucket padrão |
| `Facematch:OldSelfiesFolder` | `fotosBase` | pasta da selfie base: `{pasta}/{documento}.jpg` |
| `Facematch:ComparisonFolder` | `fotosComparar` | pasta usada por `uploadBase64ToS3` |
| `Facematch:MinSimilarity` / `MinConfidence` | `90` / `90` | thresholds padrão (a Lambda exige > 70) |
| `ApiGateway:BaseUrl` | `https://leandro-facematch-dev-api.example.dev` (fictício) | URL do API Gateway (ou gateway local) |
| `ApiGateway:RekognitionPath` | `/rekognition` | rota do gateway |
| `Redis:ConnectionString` | `localhost:6379` | vazio ⇒ cache em memória local |
| `Redis:InstanceName` | `leandro-facematch:` | prefixo das chaves |
| `Redis:ExistsTtlSeconds` / `NotFoundTtlSeconds` | `3600` / `60` | TTL do cache (existe / não existe) |
| `AWS:Region` | `sa-east-1` | região do SDK |
| `AWS:S3ServiceUrl` | (vazio) | preenchido ⇒ usa S3 compatível (mock/MinIO) com `AWS:AccessKey`/`AWS:SecretKey` |

Variáveis do gateway local (`LocalGateway`): `REKOGNITION_MODE` (`fake` padrão | `aws`), `S3_SERVICE_URL`, `S3_ACCESS_KEY`, `S3_SECRET_KEY`.

No `docker-compose.yml` essas variáveis já estão definidas para a Api e o gateway.

## Problemas comuns

| Sintoma | Causa / solução |
|---|---|
| `Cannot connect to the Docker daemon` | Docker Desktop fechado. Abra-o e espere iniciar. |
| `pull access denied for minio/...` | Imagens MinIO saíram do Docker Hub; por isso o compose usa `adobe/s3mock`. |
| `The specified bucket does not exist` | Bucket não foi criado. Recrie: `docker compose down && docker compose up -d`. Com outro S3, crie `leandro-facematch-dev`. |
| `Connection refused (...:5081)` na Api | Gateway fora do ar ou `ApiGateway__BaseUrl` errado. Veja `docker compose logs gateway`. |
| Porta em uso (`5080`, `5081`, `6379`, `9090`) | Pare o processo que usa a porta ou altere o mapeamento em `docker-compose.yml`. |
| `exists` mostra valor desatualizado | Cache de existência (TTL 3600/60 s). Use `?noCache=true` ou `redis-cli FLUSHALL`. |
| 404 no compare com `documento` | Pessoa sem selfie base: cadastre antes com `PUT /api/selfies/{documento}`. |
| Resposta 200 com `success:false` e `MinSimilarity deve ser maior que 70` | Threshold ≤ 70 recusado pela Lambda. A Api repassa a resposta do gateway com HTTP 200. |
| `Nenhuma face encontrada` no ambiente local | O Rekognition falso só aceita JPEG/PNG reais (magic bytes). |
| Compare local sempre "sem match" | Rekognition falso só dá match para bytes idênticos. Use a mesma foto ou o modo `aws`. |

## Diagrama

```mermaid
sequenceDiagram
    autonumber
    participant C as Cliente
    participant API as Facematch.Api<br/>POST /api/facematch/compare
    participant S3 as S3 (bucket)
    participant GW as API Gateway<br/>POST /rekognition
    participant L as Lambda Facematch
    participant R as Rekognition

    C->>API: Source/Target (base64 ou bucket+key), Documento?, UploadBase64ToS3?
    API->>API: Normaliza lados (Documento sem Source => fotosBase/{doc}.jpg)
    API->>API: Valida base64
    opt UploadBase64ToS3 = true
        API->>S3: PutObject (fotosComparar/...) para cada lado base64
        Note over API: lado vira bucket+key
    end
    loop cada lado bucket+key
        API->>S3: HeadObject (existe?)
        S3-->>API: ok / 404 (retorna 404 ao cliente)
    end
    API->>GW: JSON {SourceImageBase64?, TargetImageBase64?, Bucket/Key?, MinSimilarity, MinConfidence}
    GW->>L: proxy event
    L->>L: Validar() (400 se inválido)
    L->>R: DetectFaces(source)
    R-->>L: n faces (0 ou >1 => 422)
    L->>R: CompareFaces(source, target, MinSimilarity)
    R-->>L: FaceMatches
    L-->>GW: {Success, Message, Similarity, Confidence, ElapsedMilliseconds}
    GW-->>API: resposta
    API-->>C: FacematchResponse
```

```mermaid
flowchart TD
    A[Request] --> B{Source informado?}
    B -- não --> B2{Documento?}
    B2 -- sim --> B3[Source = bucket/fotosBase/doc.jpg]
    B2 -- não --> E400[400]
    B -- sim --> C
    B3 --> C{Lado = base64 ou bucket+key}
    C --> D{UploadBase64ToS3?}
    D -- sim --> U[Sobe base64 no S3 e usa keys]
    D -- não --> V
    U --> V[HeadObject nos lados S3]
    V -- não existe --> E404[404]
    V -- ok --> G[POST gateway /rekognition]
    G --> L[Lambda -> Rekognition]
```

## Variações (o que a Api monta e o que a Lambda envia ao Rekognition)

```mermaid
flowchart LR
    subgraph IN[Entrada da Api]
        V1[1 base64 x base64]
        V2[2 bucket x bucket]
        V3[3 bucket x base64]
        V4[4 base64 x bucket]
        V5[5 documento + target base64]
        V6[6 UploadBase64ToS3 = true]
    end

    V1 --> P1["Gateway: SourceImageBase64 + TargetImageBase64<br/>(sem S3)"]
    V2 --> H2[HeadObject source + target] --> P2["Gateway: SourceBucket/Key + TargetBucket/Key"]
    V3 --> H3[HeadObject source] --> P3["Gateway: SourceBucket/Key + TargetImageBase64"]
    V4 --> H4[HeadObject target] --> P4["Gateway: SourceImageBase64 + TargetBucket/Key"]
    V5 --> D5["source = bucket/fotosBase/documento.jpg"] --> H3
    V6 --> U6["PutObject de cada lado base64<br/>em fotosComparar/..."] --> H2

    P1 & P2 & P3 & P4 --> LAM

    subgraph LAM[Lambda]
        direction TB
        B1{"lado tem base64?"}
        B1 -- sim --> I1["Image.Bytes (Rekognition)"]
        B1 -- não --> I2["Image.S3Object bucket+key (Rekognition lê do S3)"]
    end
```

| # | Source | Target | S3 usado por | Observação |
|---|---|---|---|---|
| 1 | base64 | base64 | ninguém | mais simples; payload grande no gateway |
| 2 | bucket | bucket | Api (HeadObject) e Lambda (leitura) | sem tráfego de imagem no gateway |
| 3 | bucket | base64 | Api (HeadObject source), Lambda (leitura source) | fluxo atual do OcrService (modo Base64) |
| 4 | base64 | bucket | Api (HeadObject target), Lambda (leitura target) | inverso do 3 |
| 5 | documento | base64 | igual ao 3 | source = `fotosBase/{documento}.jpg` |
| 6 | qualquer base64 | qualquer | Api (PutObject), depois igual ao 2 | fluxo atual do OcrService (modo S3) |

Limites: Rekognition aceita até 5 MB por imagem em bytes (15 MB via S3Object). O API Gateway limita o payload a 10 MB, então prefira os modos com bucket para imagens grandes.

## Selfie base da pessoa (`/api/selfies`)

Selfie base = `{OldSelfiesFolder}/{documento}.jpg` no bucket padrão (a mesma usada como source no compare com `documento`).

| Método | Rota | O que faz | Respostas |
|---|---|---|---|
| PUT | `/api/selfies/{documento}` body `{ "base64": "...", "overwrite": false }` | cadastra; `overwrite=true` substitui | 201 criada, 200 substituída, 409 já existe, 400 inválido, 413 >5 MB |
| GET | `/api/selfies/{documento}/exists?noCache=false` | existe? retorna `{documento, exists, fromCache}` | 200, 400 |
| DELETE | `/api/selfies/{documento}` | remove do S3 e invalida cache | 200, 404 não existe, 400 |

- `documento` aceita só `[A-Za-z0-9._-]` (até 64, sem `..`), evitando path traversal na key do S3.
- Imagem validada: base64 válido, JPEG ou PNG (magic bytes), até 5 MB.
- PUT e DELETE checam o S3 direto (ignoram cache) antes de agir.

### Cache Redis

Cache de **existência** (não guarda imagem), chave `{InstanceName}exists:{bucket}/{key}`, valor `1`/`0`.

- Usado em `GET exists` e na checagem de bucket do `compare` (HeadObject só no cache miss).
- TTL: `ExistsTtlSeconds` (3600) para existe; `NotFoundTtlSeconds` (60) para não existe, curto para uma selfie recém-cadastrada por outro caminho aparecer logo.
- PUT/DELETE/`UploadBase64ToS3` atualizam o cache na hora.
- Redis fora do ar: só loga warning e cai para o S3 (sem erro ao cliente).
- `Redis:ConnectionString` vazio: usa cache em memória local (um processo só).
- Se alguém alterar o S3 fora da Api, o cache pode ficar defasado até o TTL; use `noCache=true` para forçar.
- Redis local: `docker compose up -d redis` (ou o compose completo).

```mermaid
sequenceDiagram
    participant C as Cliente
    participant API as Api
    participant R as Redis
    participant S3 as S3

    C->>API: GET /api/selfies/{doc}/exists
    API->>R: GET exists:bucket/key
    alt hit
        R-->>API: 1 ou 0
        API-->>C: exists, fromCache=true
    else miss
        API->>S3: HeadObject
        S3-->>API: 200 / 404
        API->>R: SET (TTL 3600s existe, 60s não existe)
        API-->>C: exists, fromCache=false
    end

    C->>API: PUT /api/selfies/{doc}
    API->>S3: HeadObject (direto)
    alt existe e overwrite=false
        API-->>C: 409
    else
        API->>S3: PutObject
        API->>R: SET exists=1
        API-->>C: 201 / 200
    end

    C->>API: DELETE /api/selfies/{doc}
    API->>S3: HeadObject (direto)
    alt não existe
        API-->>C: 404
    else
        API->>S3: DeleteObject
        API->>R: SET exists=0 (TTL curto)
        API-->>C: 200
    end
```

## Modos de entrada (combináveis por lado)

| Source | Target | Como enviar |
|---|---|---|
| base64 | base64 | `source.base64` + `target.base64` |
| bucket | bucket | `source.bucketName/imageKey` + `target.bucketName/imageKey` |
| bucket | base64 | selfie antiga no bucket + selfie nova base64 (fluxo atual do OcrService) |
| base64 | bucket | inverso |
| (documento) | base64 | só `documento` + `target.base64`: source = `fotosBase/{documento}.jpg` |

- `bucketName` omitido ⇒ usa `Facematch:BucketName`.
- Base64 vence se vier junto com bucket no mesmo lado.
- `uploadBase64ToS3: true` ⇒ equivale ao `ModoEnvioEnum.S3` original: sobe base64 em `fotosComparar/` e manda só keys ao gateway.
- `minSimilarity` / `minConfidence` opcionais (default do appsettings; Lambda exige > 70).

## Respostas

| HTTP | Origem | Motivo |
|---|---|---|
| 200 | Api | resposta do gateway/Lambda (`Success` true/false) |
| 400 | Api/Lambda | request inválido, base64 inválido, MinSimilarity/MinConfidence ≤ 70 |
| 404 | Api | objeto S3 inexistente |
| 422 | Lambda (via gateway; Api devolve 200 com `Success=false` + mensagem) | 0 ou >1 face na source |
| 500 | Api/Lambda | erro interno |

## Mapeamento com o original

| Original (`Leandro.Antifraude`) | Aqui |
|---|---|
| `OcrService.CalculoDetectarFaceByRekognition` | endpoint `POST /api/facematch/compare` |
| `FacematchService` (`ModoEnvioEnum.Base64/S3`) | `Services/FacematchService.cs` (`UploadBase64ToS3`) |
| `ApiGatewayService.PostRekoginition` | `Services/ApiGatewayClient.cs` |
| `S3Service` | `Services/S3ImageStore.cs` |
| `Leandro.Antifraude.Ocr.Facematch.Lambda` | `src/Leandro.Facematch.Lambda` (mesma lógica; modo misto por lado) |
| cadastro de selfie antiga no onboarding (`AddSelfieOnboarding`) | `/api/selfies` (PUT/GET exists/DELETE), sem regra de onboarding |
