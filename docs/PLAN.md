# Plano — Vaga.Lumi

Dec 4, 2026 · @VFernandes

As siglas e os termos usados aqui estão definidos no [GLOSSARY.md](GLOSSARY.md).

## Visão geral

Um painel pessoal que importa as vagas da Rebase Jobs, pontua cada uma contra o meu perfil e conduz a candidatura até o fim, sem cadastro manual de vagas. O repositório será público no GitHub e o projeto roda localmente com Docker, sem nuvem por enquanto. Como o código é público, segurança é requisito desde o primeiro commit, não uma fase final.

**Objetivos**

- Projeto de portfólio que demonstre nível pleno: integração robusta com API externa, arquitetura em camadas, testes, CI e segurança.
- Uso real na minha busca de emprego: menos tempo procurando vaga, mais tempo em candidaturas bem feitas.

**Escopo do MVP**

- Sincronizar o catálogo da Rebase com o banco local.
- Pontuação de compatibilidade explicável, usada para ordenar e filtrar, nunca para esconder vagas.
- Pipeline de candidaturas em kanban, sincronizado com a minha lista na Rebase.
- Currículo adaptado por vaga, em PDF: o currículo base reorganizado para destacar o que a vaga pede, sem inventar experiência.

**Fora do escopo**

- Envio automático de candidaturas.
- Republicar o catálogo da Rebase para terceiros: cada usuário usa o próprio token.
- Multiusuário aberto ao público no MVP: a aplicação nasce single-tenant (só eu), com o modelo de dados já preparado para vários usuários.

## Arquitetura e stack

O back-end .NET 10 é o único ponto que guarda segredos e conversa com serviços externos; o Next.js só desenha telas e fala com a minha API.

&#91;embedded content: arquitetura · 6 componentes internos, 3 serviços externos\]

O navegador só carrega um cookie de sessão; o token da Rebase e as chaves do LLM ficam cifrados no back-end, e o worker faz a sincronização e a geração de PDFs fora do ciclo das requisições.

| Camada | Tecnologia |
| --- | --- |
| Back-end | .NET 10 (LTS), ASP.NET Core, EF Core, FluentValidation, Polly, Serilog |
| Tarefas agendadas | Hangfire com armazenamento no PostgreSQL, ou Worker Service |
| Front-end | Next.js (App Router), TypeScript, TanStack Query, shadcn/ui |
| Banco | PostgreSQL |
| PDF | QuestPDF |
| Infraestrutura | Docker Compose (nuvem fica para depois) |

**Organização da solução .NET:** `Domain` (entidades e regras, sem dependências), `Application` (casos de uso), `Infrastructure` (EF Core, cliente da Rebase, armazenamento de arquivos, LLM), `Api` e `Worker` como pontos de entrada. Cada decisão relevante vira um ADR curto em `docs/adr`.

## Modelo de dados

O `slug` da Rebase é a chave natural de cada vaga; todo dado pessoal pertence a um `UserId`, mesmo com um único usuário no MVP.

| Entidade | Campos principais | Observações |
| --- | --- | --- |
| `User` | Id, Email, ExternalLoginId, CreatedAt | Identidade vinda do provedor de login; sem senha própria |
| `ProviderCredential` | Id, UserId, Provider (Rebase), TokenCiphertext, KeyVersion, LastValidatedAt | Token da Rebase cifrado em repouso; nunca devolvido pela API |
| `Job` | Id, Slug (único), Title, Company, Level, ContractType, Skills (jsonb), DescriptionMd, SourceUrl, Status (Open/Closed), FirstSeenAt, LastSeenAt, ClosedAt | Catálogo sincronizado; vaga encerrada continua no banco |
| `Company` | Id, Slug, Name, Website | Vem de `/api/v1/companies` |
| `Profile` | Id, UserId, Skills (com peso e anos), TargetLevel, Preferences (jsonb) | Base da pontuação |
| `Resume` | Id, UserId, Version, ContentJson, CreatedAt | Currículo base estruturado, versionado |
| `JobMatch` | JobId, UserId, Score, MatchedSkills, MissingSkills, AlgorithmVersion, ComputedAt | Recalculado quando a vaga ou o perfil mudam |
| `JobInterest` | Id, UserId, JobId, Stage, StageSince, Outcome, TrackedAt, Hidden, HiddenAt, estado da entrega | A decisão sobre uma vaga: a etapa do pipeline e a ocultação. Acompanhar é ter etapa |
| `JobInterestEvent` | Id, UserId, JobInterestId, Kind, FromStage, ToStage, Outcome, Note, OccurredAt, RecordedAt | Histórico do processo: mudanças de etapa e notas. Só cresce, e sobrevive a sair da lista |
| `ExternalJob` | Id, UserId, Url, Title, Company, DescriptionMd, RebaseExternalId | Vagas de LinkedIn, Indeed etc., espelhadas em `/eu/externas` |
| `TailoredResume` | Id, UserId, JobId, BaseVersion, Method, Status, Document, Matched, FileKey, RequestedAt, CompletedAt, Failure | Uma linha por geração, nunca sobrescrita. Guarda o documento que virou PDF; o PDF fica fora do banco, num volume local por enquanto ([adr/0025](adr/0025-tailored-resume-by-rules.md)) |
| `SyncRun` | Id, StartedAt, FinishedAt, Created, Updated, Closed, Error | Auditoria e observabilidade da sincronização |
| `AuditLog` | Id, UserId, Action, TargetId, Ip, At | Ações sensíveis: login, troca de token, exportação |

**Índices:** `Job(Slug)` único; `Job(Status, LastSeenAt)`; GIN em `Job.Skills`; `JobMatch(UserId, Score DESC)`; `JobInterest(UserId, Stage)` parcial; `JobInterestEvent(JobInterestId, OccurredAt DESC)`.

**Migrações:** EF Core Migrations versionadas no repositório e aplicadas por um passo separado do deploy, nunca pela aplicação ao subir.

## Integração com a Rebase

A sincronização roda duas vezes por dia, logo depois das varreduras da Rebase (6h e 18h, horário de Brasília), e é idempotente: rodar duas vezes seguidas não muda nada.

**Contrato usado** ([documentação](https://rebasedev.com.br/jobs/api), [guia para agentes](https://rebasedev.com.br/jobs/llms.txt))

| Endpoint | Uso no projeto |
| --- | --- |
| `GET /api/v1/meta` | Verificação de saúde e limites antes de cada sincronização (não exige token, por isso **não serve para validar token**) |
| `GET /api/v1/eu/skills` | Sonda do token: rota pequena, ligada à conta e protegida por token |
| `GET /api/v1/agent/jobs` | Carga principal: vagas com o anúncio completo |
| `GET /api/v1/jobs/{slug}` | Reprocessar uma vaga específica |
| `GET /api/v1/companies` | Dados das empresas |
| `/api/v1/eu/vagas` e `/eu/ocultas` | Espelhar "acompanhar" e "ocultar" feitos no painel |
| `/api/v1/eu/externas` | Vagas externas coladas por link |

**Fluxo da sincronização**

1. Agendamento por Hangfire (ou `BackgroundService` + Quartz) às 6h15 e 18h15 BRT, com trava distribuída para nunca rodar em paralelo.
2. Busca paginada em `/agent/jobs`; cada vaga vira um *upsert* por `Slug`, com `LastSeenAt = agora`.
3. Vagas abertas que não apareceram na rodada são marcadas `Closed`, mas o histórico do pipeline continua.
4. Vagas novas ou alteradas disparam o recálculo de `JobMatch`.
5. Grava um `SyncRun` com contagens e erro, se houver.

**Resiliência**

- Cliente HTTP tipado (`IHttpClientFactory`) com Polly: timeout, retentativa com *backoff* exponencial e *jitter* só para 5xx e falhas de rede, e *circuit breaker*.
- Limite de 60 chamadas por minuto por conta: um *rate limiter* local (token bucket) mantém margem, e o cabeçalho `X-RateLimit-Remaining` reduz o ritmo quando chega perto de zero. Resposta 429 respeita `Retry-After`.
- 401 e 403 interrompem a rodada, mas **não significam a mesma coisa** e não recebem o mesmo tratamento:
  - **401** é token ausente, inválido ou revogado. A credencial é marcada como inválida e a tela pede um token novo.
  - **403** é token *válido* numa conta sem acesso ao catálogo pela API — em geral porque a conta deixou de aceitar os e-mails "Novidades". A documentação diz explicitamente que gerar outro token não resolve, então a credencial **continua válida** e a mensagem manda ajustar a conta. Marcá-la como inválida mandaria a pessoa trocar um token que funciona.
  - **429** e **5xx** não dizem nada sobre o token: a rodada para, a credencial fica como está.
- Tudo o que vem da API é tratado como entrada não confiável: validação de esquema, tamanho máximo de campos e sanitização do Markdown do anúncio antes de renderizar.

**Escrita na Rebase** (acompanhar, ocultar, externas) passa por uma fila *outbox* no banco: a ação vale no painel na hora e é enviada à Rebase em segundo plano, com retentativa. A fila reconcilia estado, não repete eventos — o que sai é a diferença entre o que decidi e o que a Rebase já sabe.

## Compatibilidade e filtros

Toda vaga do catálogo aparece; a nota de 0 a 100 só ordena e filtra, e cada nota mostra o motivo.

**Cálculo da nota (versão 1, por regras)**

- Skills: cobertura ponderada das skills da vaga pelas do perfil, com peso maior para as obrigatórias. Sinônimos normalizados (".NET Core" = ".NET", "Postgres" = "PostgreSQL").
- Nível: bônus quando o nível da vaga bate com o alvo (Pleno), penalidade leve para Sênior e Júnior.
- Contrato: ajuste conforme preferência (PJ, CLT, EOR), sem zerar a nota.
- O resultado guarda `MatchedSkills`, `MissingSkills` e `AlgorithmVersion`, para a nota ser reproduzível e testável.

**Versão 2 (opcional):** um LLM lê o anúncio e extrai requisitos que não estão na lista de skills (anos de experiência, inglês, fuso). Entra como sinal extra, nunca substitui a regra.

**Na interface**

- Cada cartão mostra "tem: C#, PostgreSQL · falta: Go, Kafka".
- Filtros: nota mínima, skill, nível, contrato, empresa, data de publicação, status no pipeline.
- Filtros ficam na URL (`?nota=70&skill=dotnet&nivel=pleno`) para salvar e compartilhar a busca.
- Uma vaga só sai da lista quando eu a oculto; a ação vai também para `/eu/ocultas` e pode ser desfeita. Se não der para avisar a Rebase, a tela diz.

**Lacunas de skills (v2):** contagem das skills que faltam nas vagas com nota acima de 60, para orientar o que estudar.

## Segurança

O código é público, então a segurança não pode depender de segredo no código: nenhum segredo no repositório, todo dado pessoal isolado por usuário e tudo o que vem de fora tratado como não confiável.

**Modelo de ameaças**

| Ativo | Ameaça | Controle principal |
| --- | --- | --- |
| Token da Rebase | Vazamento no Git, em log ou pela API | Nunca no repositório; cifrado em repouso; nunca devolvido nem logado |
| Chave do provedor de LLM e segredo do OAuth do GitHub | Commit acidental | `dotnet user-secrets` e `.env` fora do Git; varredura de segredos |
| Currículo e dados pessoais | Acesso por outro usuário (BOLA), arquivo exposto | Filtro por `UserId` em toda consulta; PDFs servidos só pela API, depois de conferir o dono |
| Sessão do usuário | Roubo de token no navegador, CSRF | Cookie `HttpOnly`, `Secure`, `SameSite`; antiforgery; nada em `localStorage` |
| Anúncio da vaga (Markdown) | XSS armazenado | Sanitização no servidor e no front; CSP restritiva |
| Link de vaga externa | SSRF ao buscar URL arbitrária | O servidor não baixa URLs de usuário; o link vai para a Rebase, que faz a leitura |
| Prompt do LLM | Injeção de prompt pelo texto da vaga | LLM sem ferramentas, saída validada por esquema, sem segredos no prompt |
| Dependências e imagens | Pacote ou imagem com vulnerabilidade | Dependabot, CodeQL, Trivy, Actions fixadas por SHA |

**Autenticação e sessão**

- Login com GitHub (OAuth 2.0 puro — um app OAuth do GitHub não emite `id_token`, então OIDC não se aplica) no ASP.NET Core; sem senha própria, então não há senha para vazar.
- Lista de e-mails permitidos no MVP: qualquer outra conta é recusada, mesmo autenticada. Só e-mail **verificado** conta — qualquer pessoa pode *adicionar* um endereço a uma conta do GitHub, mas só quem recebe o e-mail consegue verificá-lo, e aceitar um não verificado deixaria um estranho reivindicar o endereço do dono. A lista vazia não libera ninguém.
- Padrão BFF: o back-end .NET guarda a sessão em cookie `HttpOnly; Secure; SameSite=Lax`, e o Next.js nunca manipula tokens. O navegador alcança uma única origem, o `web`; o que vai para `/api/*` é repassado ao `api` dentro da rede do Compose, então não há CORS ([ADR 0004](adr/0004-session-shape-and-single-origin.md)).
- Antiforgery do ASP.NET Core em toda requisição que altera estado.
- Sessão com expiração deslizante curta e logout que invalida **no servidor**: o cookie carrega só uma chave de sessão e o ticket fica numa tabela, então apagar a linha derruba a sessão para quem tiver uma cópia do cookie. O cookie padrão do ASP.NET Core não faz isso — ele *é* a sessão — e era uma propriedade que este documento afirmava sem o código ter. Resolvido com `ITicketStore` em [adr/0007](adr/0007-github-login-and-server-side-sessions.md).

**Autorização e API**

- Filtro global do EF Core por `UserId` em todas as entidades pessoais, com teste automatizado que tenta ler dado de outro usuário (BOLA).
- DTOs explícitos de entrada e saída: nada de expor entidade nem aceitar *binding* de campos não previstos.
- Validação com FluentValidation; limites de tamanho de corpo e de paginação.
- Rate limiting do ASP.NET Core por usuário e por IP, mais rígido em login e em geração de currículo.
- Erros no formato `ProblemDetails`, sem stack trace em produção.

**Segredos e criptografia**

- Local: `dotnet user-secrets` e `.env` fora do Git; o repositório só tem `.env.example` com valores falsos.
- Token da Rebase cifrado com ASP.NET Data Protection, validado numa rota protegida antes de ser gravado e nunca devolvido pela API. As chaves de proteção ficam num volume (`dpkeys`), fora do repositório e fora da imagem; a rotação é resolvida pelo próprio payload, que carrega o id da chave, e `KeyVersion` registra o *esquema* de cifragem, não a chave. Detalhes e o alcance real da proteção em [adr/0006](adr/0006-third-party-tokens-at-rest.md).
- Sem TLS no ambiente local: `http://localhost` é origem segura no navegador, então o cookie `Secure` funciona sem certificado. HSTS e `UseHttpsRedirection` entram quando houver publicação. Decidido em [adr/0005](adr/0005-no-local-tls.md).
- Numa publicação futura: o gerenciador de segredos do provedor de nuvem, nunca segredo em imagem ou em disco.

**Front-end**

- Cabeçalhos: CSP com `nonce`, `frame-ancestors 'none'`, `X-Content-Type-Options`, `Referrer-Policy`, `Permissions-Policy`.
- Markdown renderizado com `react-markdown` + `rehype-sanitize`; nada de `dangerouslySetInnerHTML`.
- Variáveis `NEXT_PUBLIC_*` revisadas: nenhuma pode conter segredo.

**LLM e geração de currículo**

- O texto da vaga entra no prompt como dado delimitado, nunca como instrução; o modelo não tem acesso a ferramentas nem a outros dados.
- A saída é JSON validado por esquema antes de virar PDF; texto fora do esquema é descartado.
- PDF gerado com QuestPDF (C# puro), sem navegador *headless*: elimina uma classe inteira de SSRF e XSS.
- Limite de custo por dia e por usuário; o currículo enviado ao provedor é o mínimo necessário.
- O teto (`Llm__DailyTokenLimit`, padrão 200.000 tokens em 24 horas móveis) protege a conta de quem opera a instância: um bug que repete chamadas, outras pessoas da allow-list ou uma sessão roubada gastam a chave dele. Cada pedido pendente reserva 13.000 tokens, e uma resposta sem contagem é estimada em caracteres / 4.
- Modo manual assistido: a tela mostra o prompt para colar no assistente que a pessoa já usa (uma assinatura de chat basta, sem API) e recebe a resposta de volta, passando pela mesma conferência. Sem chave e sem custo no servidor. A tela recebe, junto com o prompt e fora dele, uma impressão digital do texto; se a vaga ou o currículo mudar entre copiar e colar, a resposta é recusada e o texto precisa ser copiado de novo. Os ids das linhas levam uma marca tirada do texto delas, então uma resposta copiada de outra conversa, sobre outras linhas, é recusada na hora. Do JSON, só o envoltório é tolerado (bloco ```json ou frase em volta); o conteúdo é lido tão estritamente quanto o de um modelo ([adr/0027](adr/0027-tailored-resume-by-own-assistant.md)).

**Provedor do LLM: cada instância traz a própria chave**

- Quem clona o projeto é o operador da própria instância: escolhe o provedor e coloca a chave no `.env` ou no `dotnet user-secrets`. O repositório não tem chave nenhuma e o projeto nunca usa a chave do autor.
- Abstração `IChatClient` (Microsoft.Extensions.AI) com adaptadores por configuração: `Llm__Provider` = `Ollama`, `OpenAI`, `Anthropic`, `Gemini` ou `None`. Outros provedores compatíveis com a API da OpenAI entram pelo adaptador `OpenAI` com `Llm__Endpoint`.
- `Ollama` roda um modelo local pelo Docker Compose (`--profile ollama`, GPU opcional por `compose.gpu.yaml`): sem custo, sem chave e sem o currículo sair da máquina. O Ollama roda sem root, sem porta e numa rede sem saída para a internet.
- `None` usa o modo por regras (itens do currículo com tags, escolhidos pelas skills da vaga). O app funciona inteiro sem IA.
- A chave é configuração do servidor, nunca enviada ao front nem pedida na tela. Se um dia houver versão hospedada para vários usuários, cada um cadastra a própria chave, cifrada como o token da Rebase.

**Logs e auditoria**

- Serilog com máscara para tokens, cookies, e-mails e cabeçalho `Authorization`, aplicada num
  `ITextFormatter` que envolve outro: é o único ponto por onde todo evento passa antes de sair do
  processo, então mensagem, propriedades e exceção são cobertas pela mesma regra (`docs/adr/0009`).
- Duas famílias de regra: **padrões** para o que tem forma reconhecível e **literais** lidos da
  configuração no boot, para os segredos que não têm forma nenhuma (o *client secret* e a senha do
  banco). O sink e o formatter são código, não configuração.
- `AuditLog` para login, troca de token, exportação e exclusão de dados.
- Exclusão de conta apaga dados pessoais e PDFs (LGPD).

**Cadeia de suprimentos e repositório público**

- Gitleaks em *pre-commit* e no CI; *secret scanning* e *push protection* do GitHub ligados.
- Dependabot para NuGet, npm, Docker e Actions; `dotnet list package --vulnerable` e `npm audit` no CI.
- CodeQL para C# e TypeScript; Trivy nas imagens; lockfiles versionados.
- GitHub Actions fixadas por SHA, `permissions` mínimas no `GITHUB_TOKEN`, deploy só da `main` protegida.
- Imagens Docker *chiseled* do .NET, usuário não root, sistema de arquivos somente leitura.
- `SECURITY.md` com canal de reporte; dados de demonstração fictícios, nunca o meu currículo real.

## API do back-end

A API é versionada em `/api/v1`, publica o OpenAPI e exige sessão em todas as rotas, exceto login e saúde.

| Método e rota | O que faz | Observações de segurança |
| --- | --- | --- |
| `GET /health/live` | Processo de pé e servindo | Sem dados internos na resposta |
| `GET /health/ready` (Fase 1) | Pronto para receber tráfego: checa o PostgreSQL | Só entra com um check de verdade; sonda sem check mente por omissão |
| `GET /auth/login`, `POST /auth/logout`, `GET /auth/me` | Sessão por cookie, OAuth 2.0 com o GitHub | Logout exige antiforgery. O login tem rate limit próprio e só aceita retorno para um caminho desta origem |
| `GET /auth/antiforgery` | Entrega o token que o front devolve em `X-CSRF-TOKEN` | Sem autoridade própria: é uma das metades do *double submit* |
| `GET /me/credentials/rebase` | Diz se há token guardado e quando foi validado | Presença e data, nunca o token nem parte dele: um prefixo ainda é pedaço de segredo |
| `PUT /me/credentials/rebase` | Salva ou troca o token da Rebase | Só escrita; valida o token numa rota protegida (`/eu/skills`) antes de cifrar e gravar. Nunca devolve o token, nem cifrado |
| `DELETE /me/credentials/rebase` | Remove o token | Registrado no `AuditLog`, na mesma transação da remoção. Idempotente: remover o que não existe não é erro e não gera registro |
| `GET /jobs` | Lista com nota e filtros (`minScore`, `skill`, `level`, `contract`, `status`, `page`) | Tamanho de página com teto |
| `GET /jobs/{slug}` | Detalhe com motivo da nota | Markdown já sanitizado |
| `PUT`/`DELETE /jobs/{slug}/tracking`, `/hidden` | Acompanhar e ocultar | Ocultar vai para a *outbox* rumo à Rebase; acompanhar fica local até a fase 4 |
| `GET /pipeline` | O quadro, com as cinco etapas sempre | Projeção pessoal, limitada em número de cartões |
| `PUT /jobs/{slug}/stage` | Move o processo de etapa | Idempotente; desfecho só com `Closed`; gera uma linha no histórico |
| `POST /jobs/{slug}/events` | Anota algo no histórico sem mexer na etapa | 409 se a vaga não estiver na lista; nota de até 2000 caracteres |
| `POST /external-jobs` | Vaga externa por link | Só aceita `https`; o servidor não baixa a URL |
| `GET /profile`, `PUT /profile` | Skills e preferências | Recalcula `JobMatch` em segundo plano |
| `GET /resumes`, `POST /resumes` | Currículo base versionado | Limite de tamanho |
| `POST /jobs/{slug}/tailored-resumes` | Pede um currículo adaptado; o worker gera o PDF | 202 com a linha a acompanhar, 200 se já houver um pendente; antiforgery, rajada por usuário e limite diário com `Retry-After`. Corpo opcional `{"method":"rules"|"llm"|"manual"}`; `llm` responde 409 sem modelo configurado e 429 com `Retry-After` acima do teto de tokens; `manual` leva `answer` (até 64 KB) e `fingerprint`, responde 409 se a vaga ou o currículo mudou desde a cópia ou se ainda houver uma geração pendente para a vaga, e 422 se a resposta não estiver no formato pedido ou não trouxer exatamente as linhas enviadas |
| `GET /jobs/{slug}/tailored-resumes/prompt` | Texto para colar no próprio assistente, com a impressão digital | Não cria nada nem gasta o limite; sem cache |
| `GET /jobs/{slug}/tailored-resumes`, `GET /tailored-resumes/{id}` | Acompanha as gerações | Lista limitada; de outra pessoa é 404 |
| `GET /tailored-resumes/{id}/pdf` | Baixa o PDF | Servido pela API depois de conferir o dono, como anexo e sem cache compartilhado |
| `POST /admin/sync` | Força uma sincronização | Só o papel `Admin` |
| `DELETE /me` | Exclui conta e dados | Confirmação explícita; apaga os PDFs |

O cliente TypeScript do front é gerado do OpenAPI (orval ou openapi-typescript) no build, então uma mudança de contrato quebra a compilação do Next.js.

## Front-end Next.js

Next.js com App Router e TypeScript estrito; o front só conversa com a minha API, nunca com a Rebase nem com o LLM.

| Tela | Conteúdo |
| --- | --- |
| Vagas | Lista com nota, motivo e filtros na URL; ações de acompanhar e ocultar |
| Detalhe da vaga | Anúncio, skills que tenho e que faltam, botão "preparar candidatura" |
| Processos | Quadro por etapa, com notas e datas. Arrastar fica para depois: *drag and drop* acessível por teclado é uma tarefa própria |
| Currículos | Currículo base e PDFs adaptados por vaga |
| Perfil | Skills com peso, nível-alvo, preferência de contrato |
| Configurações | Token da Rebase (só "configurado em \<data>", nunca o valor), exclusão de conta |

**Escolhas técnicas:** TanStack Query para cache e estados de carregamento; shadcn/ui com Tailwind; dnd-kit no quadro, quando o arrastar chegar; Zod para validar formulários no cliente (a validação que vale é a do servidor); Playwright para os fluxos principais.

**Modo demonstração:** um perfil e vagas fictícios permitem que recrutadores vejam o projeto rodando sem token e sem dados reais.

## Infraestrutura

Tudo roda localmente com `docker compose up`; não há nuvem no plano atual, mas o código já nasce pronto para ela.

**Docker Compose**

- `api` (.NET 10), `worker`, `web` (Next.js) e `db` (PostgreSQL).
- Só `web` e `api` expõem porta, ligadas a `127.0.0.1`; o banco fica na rede interna do Compose.
- PDFs num volume local atrás de uma interface `IFileStorage`, que pode virar armazenamento em nuvem sem mexer no domínio.
- Segredos em `dotnet user-secrets` e `.env` fora do Git; o repositório só tem `.env.example`.
- Seed com dados fictícios para o modo demonstração.

**Pronto para nuvem, sem depender dela:** configuração só por variáveis de ambiente, imagens não root, health checks e logs em JSON. Isso serve para qualquer provedor, se e quando chegar a hora.

## CI/CD e qualidade

Nenhum código chega à `main` sem passar por build, testes e varreduras de segurança.

**Testes**

- Unidade (xUnit): pontuação, normalização de skills, regras do pipeline.
- Integração: Testcontainers com PostgreSQL real e WireMock simulando a Rebase (429, 401, 5xx, paginação, vaga encerrada).
- Segurança: teste de BOLA (usuário A não lê dado de B), teste de que o token nunca aparece em resposta nem em log, teste de cabeçalhos.
- Front: Vitest nos componentes e Playwright nos fluxos principais.
- Arquitetura: NetArchTest garante que o domínio não depende da infraestrutura.

**Pipeline no GitHub Actions**

1. Pull request: build .NET e Next.js, testes, cobertura, lint (`dotnet format`, ESLint), Gitleaks, CodeQL, auditoria de pacotes.
2. Merge na `main`: build das imagens, Trivy e publicação no GitHub Container Registry.
3. ZAP *baseline scan* contra a aplicação rodando no próprio CI, com Docker Compose.
4. Deploy: fora do escopo por enquanto; quando existir, usa o OIDC do GitHub Actions (sem chave guardada no GitHub) e migrações em passo separado. Esse OIDC é real e não tem relação com o login de usuário, que é OAuth 2.0 puro — ver [GLOSSARY.md](GLOSSARY.md#oidc).

**Regras do repositório:** `main` protegida, PR obrigatório, checks obrigatórios, Dependabot semanal, README com diagrama e GIF de demonstração, ADRs curtos em `docs/adr` para as decisões de arquitetura.

## Roteiro

Seis fases em sequência; cada uma termina com algo demonstrável e com os controles de segurança daquela fase já prontos.

**Fase 0 — Fundação segura** (pronta quando o repositório público tem CI verde e nenhum segredo)

- [x] Repositório com `.gitignore`, `.env.example`, `SECURITY.md`, licença e README inicial
- [x] Gitleaks em *pre-commit*; *secret scanning* e *push protection* ligados
- [x] Solução .NET 10 em camadas (Domain, Application, Infrastructure, Api, Worker)
- [x] App Next.js
- [x] Docker Compose com API, worker, PostgreSQL e web
- [x] CI com build, testes, CodeQL, Dependabot e Actions fixadas por SHA

**Fase 1 — Autenticação e credenciais** (pronta quando eu logo e salvo o token cifrado)

- [x] Login OAuth com o GitHub, cookie BFF, antiforgery e lista de e-mails permitidos
- [x] Tela e endpoint para salvar o token da Rebase, validado em `/eu/skills` e cifrado
- [x] Filtro global por `UserId` e teste de BOLA
- [x] Serilog com máscara de dados sensíveis

**Fase 2 — Sincronização** (pronta quando o catálogo atualiza sozinho duas vezes por dia)

- [x] Cliente tipado da Rebase com Polly e *rate limiter*
- [x] Job agendado com *upsert* por `Slug`, fechamento de vagas e `SyncRun`
- [x] Testes de integração com WireMock (429, 401, 5xx)
- [x] Sanitização do Markdown dos anúncios

**Fase 3 — Compatibilidade e lista de vagas** (pronta quando vejo todas as vagas ordenadas por nota, com motivo)

- [x] Perfil com skills e pesos; normalização de sinônimos
- [x] Cálculo de `JobMatch` versionado e testado
- [x] Tela de vagas ordenada pela nota, com filtros na URL
- [x] Página da vaga com o anúncio sanitizado e o motivo da nota
- [x] Acompanhar e ocultar uma vaga (decisão local, com filtro na lista)
- [x] *Outbox* que leva a ocultação para a Rebase, com repetição e *backoff*

**Fase 4 — Pipeline e currículo adaptado** (pronta quando gero um PDF por vaga e acompanho a candidatura)

- [x] Kanban com histórico de estágios
- [x] Levar a etapa para a Rebase (`PUT`/`DELETE /eu/vagas/{slug}`), pelo mesmo *outbox* da ocultação; `encerrada` também oculta a vaga lá, e a passada desoculta de volta quando a ocultação não foi decisão daqui
- [ ] Levar o histórico para a Rebase: nota é evento, não estado, e pede fila por evento com dedupe próprio
- [x] Currículo base estruturado e versionado: cada edição é uma versão imutável, salvar sem mudar nada não cria versão
- [x] Currículo adaptado por regras (`Llm__Provider=None`): seleciona e reordena linhas pelas skills da vaga, sem reescrever; PDF com QuestPDF, gerado pelo worker e guardado atrás de `IFileStorage` ([adr/0025](adr/0025-tailored-resume-by-rules.md))
- [x] Rate limit na geração: rajada por usuário na rota e limite diário contado no banco
- [x] Currículo adaptado por LLM: o modelo só reescreve as linhas que as regras mantiveram, a resposta é validada por esquema e conferida linha a linha (números e tecnologias precisam estar no original), com teto diário de tokens por usuário ([adr/0026](adr/0026-tailored-resume-by-model.md))
- [x] Currículo adaptado com o assistente da própria pessoa: copiar o prompt, colar a resposta, mesma conferência, sem chave nem custo no servidor ([adr/0027](adr/0027-tailored-resume-by-own-assistant.md))

**Fase 5 — Vitrine** (pronta quando qualquer pessoa sobe a demonstração com um comando)

- [ ] `docker compose up` sobe a demonstração com dados fictícios
- [ ] Dockerfiles verificados com hadolint e Trivy
- [ ] ZAP *baseline scan* no CI
- [ ] README com diagrama, GIF e seção de segurança

**Depois do MVP:** vagas externas por link, lacunas de skills, alertas diários, servidor MCP próprio em C# e a Lumi como ações no detalhe da vaga (respostas de triagem, preparo de entrevista, mensagem ao recrutador), sem chat aberto: perguntas livres ficam com o servidor MCP.

## Riscos e decisões em aberto

O maior risco externo é a dependência de uma API beta de terceiros; o maior risco interno é o escopo crescer antes do MVP estar no ar.

| Risco | Mitigação |
| --- | --- |
| A API da Rebase é beta e pode mudar ou sair do ar | Camada anticorrupção isolando o contrato; testes de contrato; dados locais continuam utilizáveis |
| Termos de uso da Rebase restringirem usos | Ler os termos antes de publicar; nunca republicar o catálogo; cada usuário usa o próprio token |
| Token exige aceitar os e-mails "Novidades" | Tratar 403 com mensagem clara na tela de configurações |
| Custo do LLM | Geração só sob demanda, teto diário de tokens por usuário conferido antes de enfileirar (com reserva por pedido pendente), saída limitada a 6.000 tokens, sem retentativa automática ([adr/0026](adr/0026-tailored-resume-by-model.md)) |
| Escopo crescer (MCP, alertas, multiusuário, nuvem) antes do MVP | Fases fechadas; itens novos entram em "Depois do MVP" |

**Decisões em aberto**

- Provedor de LLM padrão no meu uso: um provedor pago ou Ollama local, considerando qualidade, custo e retenção de dados.
- Nome escolhido: Vaga.Lumi, com a assistente Lumi. Falta conferir a disponibilidade no GitHub e, se houver publicação, do domínio.
- Publicação em nuvem: se e onde, só depois do MVP.
