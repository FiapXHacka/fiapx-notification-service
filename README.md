# fiapx-notification-service

Serviço de notificações da plataforma **FIAP X** (.NET 10). Mantém uma projeção local dos usuários a partir de
`user.registered` e envia e-mail quando o processamento de um vídeo falha (e, opcionalmente, quando termina).

> Parte da plataforma FIAP X: arquitetura, ADRs e contratos ficam em [`FiapXHacka/fiapx`](https://github.com/FiapXHacka/fiapx).

[![Quality Gate](https://sonarcloud.io/api/project_badges/measure?project=FiapXHacka_fiapx-notification-service&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=FiapXHacka_fiapx-notification-service)

## Platform overview

```
identity-service ── user.registered ─────────┐
video-processor ── video.processed ──────────┤──▶ RabbitMQ (fiapx.events) ──▶ notification-service.events (quorum, DLQ)
video-processor ── video.processing-failed ──┘                                       │
                                                                                     ▼
                                                     notification-service (este repo) ── SMTP ──▶ usuário
                                                              │
                                                       notification_db (Postgres)
```

## Status

| Issue | Escopo | Situação |
|---|---|---|
| #1 | Scaffold: Clean Architecture, consumer RabbitMQ com inbox, EF Core, JWT, health, OTel, CI + Sonar | feito |
| #2 | Projeção `user_contacts` a partir de `user.registered` | feito |
| #3 | E-mail de falha (`video.processing-failed`) | feito |
| #4 | Retry de envio com backoff exponencial e métrica `fiapx_notifications_total` | feito |
| #5 | E-mail de sucesso | em revisão (#28) |

Os três tipos ligados à fila têm handler. O de `video.processed` só confirma a mensagem (via inbox) até o e-mail de
sucesso (#5) existir, para os eventos não irem para a DLQ.

### Projeção de contatos (#2)

`user.registered` vira um **upsert atômico** em `user_contacts`:

```sql
INSERT ... ON CONFLICT (user_id) DO UPDATE SET ... WHERE user_contacts.updated_at < excluded.updated_at
```

- `updated_at` é o `time` do evento (em UTC), não a hora do processamento. O evento mais novo sempre vence, em qualquer
  ordem de processamento. Um evento mais antigo que chega atrasado recebe `ack` e não altera nada.
- Um único comando, em vez de ler e depois gravar: com `ConsumerConcurrency=4`, dois eventos do mesmo usuário podem rodar
  ao mesmo tempo. Ler e depois gravar daria conflito de chave primária ou *lost update* (o evento mais antigo faria
  commit por último e venceria).
- Mesmo `id` de mensagem → inbox, o handler não roda de novo. E-mail sem `@` ou nome vazio → `InvalidMessageDataException` → DLQ.

### E-mail de falha (#3)

Segue o [ADR-0012](https://github.com/FiapXHacka/fiapx/blob/main/docs/adr/0012-notificacao-por-email.md): **o e-mail nunca é enviado
dentro da transação do consumer.**

1. `video.processing-failed` → o handler grava a notificação `PENDING` (com `errorCode` e `errorMessage`) na mesma transação
   da inbox, com `INSERT ... ON CONFLICT (video_id, type) DO NOTHING`. Vários eventos de falha do mesmo vídeo (worker e
   reconciliador, reentrega) geram **um** e-mail, mesmo processados ao mesmo tempo.
2. O `NotificationSender` (`BackgroundService`) pega uma notificação por transação com `FOR UPDATE SKIP LOCKED`: réplicas
   não enviam o mesmo e-mail. Ele envia via SMTP (MailKit) e marca `SENT` logo depois que o servidor aceita.
3. **Contato que ainda não chegou** (o `user.registered` atrasou): o evento recebe ack mesmo assim, e a notificação espera
   o contato. O sender só pega notificações cujo contato já existe. Depois de `Notifications:ContactWaitTimeout` sem
   contato, a notificação vira `FAILED`. Isso evita o `nack(requeue)`, que o ADR-0007 proíbe para falhas, porque gastaria
   o limite de entregas em milissegundos.
4. Falha no SMTP: ver "Retry de envio (#4)" abaixo.

### Retry de envio (#4)

SMTP fora do ar não perde a notificação nem a repete em loop (ADR-0012):

- A falha incrementa `attempts`, grava `last_error` e agenda `next_attempt_at` com **backoff exponencial**:
  `RetryBaseDelay` × 2^(falhas − 1), limitado a `RetryMaxDelay`, com ±20% de jitter (padrão: 30 s, depois 60 s).
  O sender só pega notificações `PENDING` já vencidas.
- Depois de `MaxSendAttempts` (3) tentativas, a notificação fica `FAILED`.
- A espera está **na linha**, não em memória (por isso não usei Polly, como a issue sugeria): sobrevive a um restart,
  outra réplica continua de onde parou, e o sender não fica parado esperando enquanto há outras notificações para enviar.
- Métrica `fiapx.notifications{status, type}` (Prometheus: `fiapx_notifications_total`), com `status` = `sent`,
  `retry` ou `failed`, registrada só depois do commit.
- Testado com o SMTP inacessível (3 tentativas espaçadas, depois `FAILED`) e com um SMTP que falha duas vezes e volta
  (enviado na 3ª tentativa, respeitando o backoff).

O texto do e-mail (HTML + texto puro) traz um motivo amigável por `errorCode` e, como detalhe, a mensagem segura do worker.
Para um código desconhecido, usa só a mensagem do worker. O evento não traz o nome do arquivo, então o e-mail identifica
o vídeo pelo id.

## Estrutura

```
src/
  FiapX.Notification.Domain/          UserContact, UserNotification (+ enums)
  FiapX.Notification.Application/     Messaging: CloudEvent<T>, IIntegrationEventHandler; Contacts: contrato de user.registered
  FiapX.Notification.Infrastructure/  Persistence (EF Core + Npgsql, migrations), Messaging (RabbitMQ.Client),
                                      health checks, DI
  FiapX.Notification.Api/             Program.cs, JWT (JWKS do identity-service), OpenTelemetry, /health
tests/
  FiapX.Notification.UnitTests/         domínio, envelope CloudEvent, dispatcher, topologia, JWKS
  FiapX.Notification.IntegrationTests/  Postgres + RabbitMQ reais (Testcontainers) atrás da API real
db/schema.sql                          DDL equivalente à migration InitialCreate
```

### Consumo de mensagens (ADR-0006 / ADR-0007)

- Envelope **CloudEvents 1.0** (JSON), sem MassTransit, com `RabbitMQ.Client` 7 (API assíncrona).
- Topologia declarada no startup, idêntica a `fiapx/local/rabbitmq/definitions.json`: exchange `fiapx.events` (topic),
  DLX `fiapx.dlx`, fila **quorum** `notification-service.events` (`x-delivery-limit` 5) ligada a `user.registered`,
  `video.processed` e `video.processing-failed`, e a DLQ `notification-service.events.dlq`.
- O `BasicConsume` só acontece se houver ao menos um `IIntegrationEventHandler` registrado.
- Paralelismo: `PrefetchCount` 16 e `ConsumerConcurrency` 4. Cada mensagem tem seu próprio escopo de DI e sua transação.
  Um *advisory lock* por id de mensagem garante que duas cópias da mesma mensagem não rodem o handler ao mesmo tempo.

| Situação | Resposta ao broker |
|---|---|
| Handler concluiu (efeito + inbox na mesma transação) | `ack` |
| Duplicata (`(message_id, consumer)` já está na inbox) | `ack` |
| Tipo que não está ligado à fila, ou envelope sem `id`/`type` | `ack` + log de aviso |
| Tipo ligado à fila, mas ainda sem handler | `reject` sem requeue → DLQ, para não perder o evento |
| Tipo conhecido com `data` inválido (`InvalidMessageDataException`) | `reject` sem requeue → DLQ, sem retry |
| Handler lança exceção | retry em processo (`MaxHandlerAttempts`, padrão 3), backoff exponencial com jitter a partir de `HandlerRetryDelay` (200 ms); esgotou → `reject` → DLQ |
| Desligamento durante o processamento | `nack` com requeue (gasta uma entrega do `x-delivery-limit`) |
| Processo cai no meio | o broker reentrega e conta a entrega; o `x-delivery-limit` manda para a DLQ |

`nack` com requeue nunca é usado para falha: a reentrega é imediata, sem backoff (ADR-0007).
Os handlers lançam `InvalidMessageDataException` para qualquer dado que não passe na validação.

## Configuração

Chaves canônicas, iguais nos três serviços .NET. Credenciais nunca ficam no `appsettings.json`: vêm só do ambiente.

| Chave (variável: `Seção__Chave`) | Padrão | Descrição |
|---|---|---|
| `ConnectionStrings:Postgres` | `Host=localhost;…;Database=notification_db` (sem senha) | A senha vem do ambiente (`…;Password=…`) |
| `RabbitMq:Uri` | `amqp://localhost:5672/` | Usuário e senha vêm do ambiente (`amqp://user:pass@host/`) |
| `RabbitMq:ClientName` | `notification-service` | Nome da conexão no RabbitMQ |
| `RabbitMq:Exchange` / `RabbitMq:DeadLetterExchange` | `fiapx.events` / `fiapx.dlx` | Exchanges da plataforma |
| `RabbitMq:PrefetchCount` | `16` | Mensagens sem ack entregues ao consumidor |
| `RabbitMq:ConsumerConcurrency` | `4` | Mensagens processadas em paralelo |
| `RabbitMq:MaxHandlerAttempts` | `3` | Tentativas em processo antes da DLQ |
| `RabbitMq:HandlerRetryDelay` | `00:00:00.200` | Primeiro intervalo de retry (dobra a cada tentativa) |
| `Auth:Issuer` | `http://localhost:8080` | Issuer público (URL do gateway), igual ao `iss` do token |
| `Auth:Audience` | `fiapx-api` | |
| `Auth:MetadataAddress` | `http://localhost:8091/.well-known/openid-configuration` | Discovery OIDC do identity-service, alcançável pelo serviço |
| `Auth:RequireHttpsMetadata` | `true` (`false` em Development) | `false` só localmente e no compose |
| `Database:MigrateOnStartup` | `false` | `true` no docker-compose |
| `Smtp:Host` / `Smtp:Port` | `localhost` / `1025` | Mailpit no compose; interface SMTP do SES na AWS (porta 587) |
| `Smtp:From` | `FIAP X <no-reply@fiapx.local>` | Remetente |
| `Smtp:Username` / `Smtp:Password` | vazios | Credenciais SMTP do SES (Secrets Manager); vazias para o Mailpit |
| `Smtp:Security` | `Auto` | `Auto` usa STARTTLS quando o servidor oferece; `None`, `StartTls`, `SslOnConnect` |
| `Notifications:PollInterval` | `00:00:02` | Intervalo do sender quando não há o que enviar |
| `Notifications:MaxSendAttempts` | `3` | Tentativas de envio antes de `FAILED` |
| `Notifications:RetryBaseDelay` / `RetryMaxDelay` | `00:00:30` / `00:10:00` | Backoff entre tentativas (dobra a cada falha, ±20%) |
| `Notifications:ContactWaitTimeout` | `00:15:00` | Quanto uma notificação espera o `user.registered` do usuário |
| `OTEL_EXPORTER_OTLP_ENDPOINT` / `OTEL_SERVICE_NAME` | — / `notification-service` | Exportação OTLP |

A fila, a DLQ e o limite de entregas são constantes no código (`RabbitMqTopology`), porque fazem parte do contrato da topologia.

Endpoints: `GET /health/live` e `GET /health/ready` (anônimos) e `GET /notifications`, que exige JWT e lista as 50
notificações mais recentes do usuário do token (`sub`). O token é validado (RS256, issuer, audience e expiração) com as
chaves do documento de discovery do identity-service.

## Desenvolvimento

Requisitos: .NET SDK 10 (`global.json`) e Docker (os testes de integração usam Testcontainers).

```bash
dotnet build FiapX.Notification.slnx
dotnet test FiapX.Notification.slnx
docker build -t fiapx-notification-service .
```

Sem o SDK 10 instalado localmente:

```bash
docker run --rm -v "$PWD":/src -w /src \
  -v /var/run/docker.sock:/var/run/docker.sock \
  -e TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal --add-host=host.docker.internal:host-gateway \
  mcr.microsoft.com/dotnet/sdk:10.0 dotnet test FiapX.Notification.slnx
```

### Banco (ADR-0009)

As migrations do EF Core são a fonte da verdade. O `db/schema.sql`, que é o script entregue no hackathon, é a saída
de `migrations script --idempotent`, e o CI falha se o modelo tiver mudanças sem migration ou se o script estiver
desatualizado.

```bash
dotnet tool restore   # dotnet-ef 10.0.15, fixado em .config/dotnet-tools.json
EF="-p src/FiapX.Notification.Infrastructure -s src/FiapX.Notification.Infrastructure"
dotnet ef migrations add <Nome> $EF -o Persistence/Migrations
dotnet ef migrations script --idempotent $EF -o db/schema.sql
```

`Database:MigrateOnStartup=true` é seguro com várias réplicas subindo juntas porque `MigrationLock` envolve a migração
inteira num `pg_advisory_lock` de sessão. O lock nativo **não basta**: o Npgsql trava a `__EFMigrationsHistory` dentro da
transação, e o EF Core 10 faz commit a cada migration. O lock é solto entre uma migration e outra, enquanto a lista de
pendentes foi lida uma vez só. Com duas migrations pendentes, outra réplica aplica a segunda nesse intervalo, e esta falha
ao aplicá-la de novo ("column already exists"). Um teste de integração roda 4 migrações simultâneas num banco vazio.

## CI

`.github/workflows/ci.yml`: build → testes (unitários e integração) com cobertura → SonarQube Cloud (secretless, via OIDC)
→ build da imagem. `commit-lint.yml` valida Conventional Commits em inglês e reprova `Co-authored-by`.
