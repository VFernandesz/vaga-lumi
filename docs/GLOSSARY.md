# Glossário

Este projeto mistura vocabulário de áreas distintas — segurança web, .NET, PostgreSQL, LLM, CI e
containers — e usa siglas livremente no [PLAN.md](PLAN.md), no
[ARCHITECTURE.md](ARCHITECTURE.md) e nos [ADRs](adr/). Esta página define cada termo que aparece
neles, com exemplo quando o exemplo ensina mais rápido que a definição.

Só entram termos que realmente aparecem no repositório. Se um termo está aqui, ele é usado em
algum lugar; se não está aqui e você topou com ele, é lacuna desta página — abra uma issue.

| | |
| --- | --- |
| **Autenticação e sessão** | [OAuth 2.0](#oauth-20) · [OIDC](#oidc) · [BFF](#bff) · [HttpOnly, Secure, SameSite](#httponly-secure-samesite) · [Antiforgery / CSRF](#antiforgery-csrf) · [Double submit](#double-submit-o-padrão-do-antiforgery) · [Lista de permissão](#lista-de-permissão-allow-list) · [E-mail verificado](#sonda-de-token-da-conta-e-mail-verificado) · [Ticket store](#ticket-store-sessão-no-servidor) · [Data Protection](#data-protection) |
| **Autorização e dados pessoais** | [BOLA](#bola) · [Global query filter](#global-query-filter) · [DTO](#dto) · [FluentValidation](#fluentvalidation) · [Trilha de auditoria](#trilha-de-auditoria-append-only) |
| **Navegador e conteúdo externo** | [CSP](#csp) · [nonce](#nonce) · [strict-dynamic](#strict-dynamic) · [XSS](#xss) · [Sanitização](#sanitização) · [Markdig](#markdig) · [SSRF](#ssrf) · [HSTS](#hsts) · [NEXT_PUBLIC_](#next_public_) |
| **Observabilidade e erros** | [Serilog](#serilog) · [Log estruturado](#log-estruturado) · [Mascaramento](#mascaramento) · [ProblemDetails](#problemdetails) · [Liveness e readiness](#liveness-e-readiness) |
| **Banco e persistência** | [EF Core](#ef-core) · [Npgsql](#npgsql) · [Migration](#migration) · [Upsert](#upsert) · [Idempotência](#idempotência) · [Outbox](#outbox) · [jsonb e índice GIN](#jsonb-e-índice-gin) · [Testcontainers](#testcontainers) |
| **Integração com a Rebase** | [Rebase Jobs](#rebase-jobs) · [slug](#slug) · [Rate limit e token bucket](#rate-limit-e-token-bucket) · [Polly](#polly) · [401 e 403 na Rebase](#401-e-403-na-rebase) · [Sonda de token](#sonda-de-token) · [WireMock](#wiremock) |
| **Compatibilidade e perfil** | [Skill canônica](#skill-canônica) · [Sinônimo de skill](#sinônimo-de-skill) · [Dobra de texto](#dobra-de-texto-fold) · [Peso e anos](#peso-e-anos) |
| **LLM** | [LLM](#llm) · [Lumi](#lumi) · [IChatClient](#ichatclient) · [Prompt injection](#prompt-injection) · [Saída estruturada](#saída-estruturada) · [Ollama](#ollama) · [QuestPDF](#questpdf) |
| **Build, CI e containers** | [CPM](#cpm) · [Lockfile e locked-mode](#lockfile-e-locked-mode) · [NetArchTest](#netarchtest) · [CodeQL](#codeql) · [gitleaks](#gitleaks) · [Trivy](#trivy) · [Fixar por SHA](#fixar-por-sha) · [Chiseled](#chiseled) · [Hangfire](#hangfire) |
| **Cuidado** | [Nomes que confundem neste projeto](#nomes-que-confundem-neste-projeto) |

---

## Autenticação e sessão

Autenticação responde *quem é você*. Autorização responde *o que você pode fazer*. São etapas
diferentes, e confundi-las é a origem do [BOLA](#bola).

### OAuth 2.0

Protocolo para entrar usando outra conta — "Entrar com GitHub" — sem criar senha aqui. O provedor
confirma a identidade e devolve um código que o servidor troca por um token de acesso. O projeto
não guarda senha nenhuma, então não há senha para vazar.

### OIDC

*OpenID Connect.* Uma camada sobre o OAuth 2.0 que padroniza **quem a pessoa é**, num `id_token`
assinado. OAuth puro dá permissão de acesso; OIDC dá identidade.

> **Atenção, porque o nome engana:** o GitHub **não** implementa OIDC para login de usuário — OAuth
> apps do GitHub são OAuth 2.0 puro, sem `id_token` e sem documento de descoberta. Então o login
> deste projeto usa `AddOAuth` com os endpoints do GitHub, nunca `AddOpenIdConnect`.
>
> O `PLAN.md` dizia "login OIDC" e foi corrigido. Onde ele ainda fala em OIDC — no passo de deploy —
> o termo está certo: o **OIDC do GitHub Actions** existe e serve para autenticar na nuvem sem
> guardar chave. São dois assuntos sem relação, com o mesmo nome.

### BFF

*Backend for Frontend.* O Next.js fica na frente e é o único que conversa com a API; o navegador
nunca alcança a API diretamente. Consequência prática: o token de sessão nunca passa pelo
JavaScript do navegador, e a chave do LLM e o token da Rebase nunca saem do servidor.

No repositório isso é verificável, não aspiracional: `web/src/lib/api.ts` é o único módulo que
chama a API, e `API_BASE_URL` deliberadamente não é [`NEXT_PUBLIC_`](#next_public_).

### HttpOnly, Secure, SameSite

Três atributos do cookie de sessão, cada um contra um ataque diferente:

| Atributo | Impede |
| --- | --- |
| `HttpOnly` | O JavaScript da página ler o cookie. Um XSS deixa de virar roubo de sessão. |
| `Secure` | O cookie viajar por HTTP sem criptografia. **Exige HTTPS, inclusive local.** |
| `SameSite=Lax` | O cookie ser enviado num POST vindo de outro site — o caso clássico de CSRF. |

### Antiforgery (CSRF)

*Cross-Site Request Forgery.* O navegador envia o cookie de sessão **automaticamente** para o seu
domínio, não importa qual página disparou a requisição. Então um site qualquer pode conter:

```html
<form action="https://vagalumi.exemplo/api/v1/jobs/vaga-dos-sonhos/hide" method="POST"></form>
<script>document.forms[0].submit()</script>
```

O seu cookie vai junto. Para a API, parece você ocultando a vaga.

Um formulário HTML só consegue enviar `GET` ou `POST` — e é exatamente por isso que nenhuma
operação que muda estado pode ser um `GET`. Um `<img src="...">` apontando para um `GET` que
apaga algo já seria o ataque completo.

A analogia: o cookie é o seu rosto no banco — o caixa te reconhece. Mas se alguém te empurrar
porta adentro com um formulário já preenchido na mão, o seu rosto continua funcionando.

**O token antiforgery** é um valor aleatório que a sua página recebe e devolve num cabeçalho. O
site atacante não consegue *lê-lo*, porque a política de origem do navegador impede. Logo, "sabe o
token" equivale a "veio da minha página".

> **Por que os dois, se `SameSite=Lax` já bloqueia o exemplo acima?** Porque `evil.exemplo.com` e
> `api.exemplo.com` são *same-site*: o cookie vai. `SameSite` sozinho parece suficiente até o dia
> em que um subdomínio é comprometido.

### Lista de permissão (allow-list)

Só e-mails numa lista fechada podem usar a instância. Quem autentica com sucesso mas está fora da
lista recebe 403 — autenticado e não autorizado são estados distintos.

Detalhe que mete gente em apuros: o e-mail precisa estar **verificado** no provedor. Sem isso,
qualquer pessoa cadastra o seu e-mail numa conta dela e entra.

### Ticket store (sessão no servidor)

Por padrão, o cookie de autenticação do ASP.NET Core **é** a sessão: ele carrega o "ticket" (as
claims) cifrado, e o servidor não guarda nada. A consequência incomoda: `SignOutAsync` só pede ao
navegador para apagar o cookie, então uma cópia feita antes continua valendo até expirar.

Um *ticket store* inverte isso. O cookie carrega só uma chave; o ticket fica numa tabela. Sair
apaga a linha, e a sessão morre para quem tiver a cópia. É o que o Vaga.Lumi faz, porque o plano
já prometia "logout que invalida no servidor" — e essa promessa não se cumpre sozinha.

O preço: um login escreve no banco e toda requisição autenticada lê uma linha.

### Double submit (o padrão do antiforgery)

O token de [antiforgery](#antiforgery-csrf) vem em duas metades que precisam combinar: uma num
cookie e outra num cabeçalho (`X-CSRF-TOKEN`). O ataque que isso impede é simples: um site atacante
consegue fazer o navegador enviar o cookie — é o que o navegador faz sozinho —, mas não consegue
montar o cabeçalho, porque obter a outra metade dependeria de contornar a [origem](#bff).

Onde é fácil errar: a metade do cabeçalho não precisa vir do cookie. Aqui a página pega esse valor
do **corpo** de `GET /auth/antiforgery`, então o cookie do antiforgery continua `HttpOnly`, igual ao
de sessão. O padrão em que o JavaScript lê o cookie para montar o cabeçalho existe — é o
`XSRF-TOKEN` do Angular —, mas é outro desenho, e confundir os dois custa deixar uma metade legível
por qualquer script da página sem ganhar nada.

### Sonda de token da conta (e-mail verificado)

No GitHub, qualquer pessoa pode **adicionar** qualquer endereço de e-mail à própria conta; só quem
recebe a mensagem consegue **verificar**. Por isso a
[lista de permissão](#lista-de-permissão-allow-list) é conferida apenas contra endereços
verificados: aceitar um não verificado deixaria um estranho
digitar o e-mail do dono na conta dele e entrar como o dono.

### Data Protection

Biblioteca do ASP.NET Core que cifra e decifra dados, gerenciando as chaves. É o que cifra o
[token da Rebase](#rebase-jobs) antes de gravar no banco.

O payload cifrado carrega o identificador da chave, então rotação de chave não quebra o que já
estava gravado. Duas consequências operacionais, registradas em
[adr/0006](adr/0006-third-party-tokens-at-rest.md):

- As chaves precisam de um **volume gravável** (`dpkeys`), porque o sistema de arquivos dos
  containers é somente leitura. O detalhe que custa caro: se esse volume não for gravável pelo
  usuário não-root do container, a aplicação **sobe e se declara saudável**, cai para uma chave
  em memória e todo token gravado naquela execução fica ilegível no próximo reinício.
- No disco, as chaves ficam em XML **não** cifrado. Ou seja: "token cifrado em repouso" protege
  contra dump do banco e backup vazado, **não** contra quem já tem a máquina.

---

## Autorização e dados pessoais

### BOLA

*Broken Object Level Authorization.* Item **nº 1** do OWASP API Security Top 10 — a falha mais
comum em APIs, com folga. A API confere *"você está logado?"* e esquece de conferir *"isso é seu?"*.

```http
GET /api/v1/tailored-resumes/42/download
Cookie: vagalumi.session=<sessão válida do Bob>
```

Sessão válida, Bob está na lista de permissão. ✅ Serve o arquivo — só que o currículo 42 é da
Alice, com o nome, o telefone e o histórico dela dentro.

A analogia: o cartão abre a porta do hotel (autenticação — você é hóspede). Mas se o elevador para
em qualquer andar e toda porta abre com o mesmo cartão, falta a segunda pergunta: *é o seu quarto?*

**Por que é tão comum:** não dá erro, nenhum teste quebra, tudo funciona perfeitamente para todo
mundo — inclusive para quem não deveria. Só aparece quando alguém troca um número na URL, ou quando
vaza. Existe também o BFLA (*function level*), que é "você pode chamar o endpoint de admin?"; o
BOLA é mais sutil, porque o endpoint é o certo e só o **dono do dado** é outro.

**Como o projeto trata:** [global query filter](#global-query-filter) por `UserId`, e um teste
automatizado por entidade pessoal provando que o usuário A não lê nem altera o dado do B. A
resposta é **404, não 403** — um 403 confirmaria que o id existe, servindo de oráculo para
enumerar ids.

### Global query filter

Um `WHERE UserId = <você>` que o EF Core gruda **automaticamente** em toda consulta à entidade,
para ninguém poder esquecer. Para o Bob, a linha da Alice simplesmente não existe.

**Um filtro cobre só leitura.** Nada nele impede gravar uma linha com o `UserId` de outro — e o
filtro depois esconderia o resultado justamente de quem foi roubado. Por isso o projeto tem a
contraparte: o `SaveChanges` do `AppDbContext` recusa escrever uma entidade `IUserOwned` que não
seja do usuário atual, e recusa escrever sem usuário nenhum.

O que continua fora do alcance dele: `IgnoreQueryFilters()` desliga, SQL cru passa por fora, e uma
entidade pessoal nova que esqueça de declarar `IUserOwned` fica sem proteção. Esse último caso tem
teste: dois testes enumeram o modelo nas duas direções, um exigindo filtro em tudo que declara a
interface e outro exigindo a interface em tudo que tem coluna `UserId`.

**O detalhe que vira vazamento silencioso:** o EF guarda o modelo em cache uma vez por tipo de
contexto, então um filtro que *capture* o id do usuário serve o primeiro usuário para todo mundo
depois dele. O valor tem que ser lido da instância do contexto a cada consulta. Sabotar isso
compila sem erro e passa no teste de BOLA mais óbvio — só um teste que consulta alternando usuários
pega.

### DTO

*Data Transfer Object.* Um objeto feito só para entrar ou sair da API, separado da entidade do
banco. Evita expor coluna sem querer e evita que um campo enviado pelo cliente caia direto numa
propriedade que ele não deveria poder escrever.

### FluentValidation

Biblioteca .NET para validar entrada com regras declarativas — obrigatoriedade, tamanho máximo,
formato. No projeto vale para toda entrada, com limite de tamanho e página máxima na paginação.

Uma pergunta justa: por que validar de novo se a entidade de domínio já recusa o valor? Porque ela
recusa **lançando exceção**, o que está certo para uma invariante de domínio e errado como resposta
HTTP — exceção não tratada vira 500, que não diz nada a quem chamou. O validador transforma a mesma
regra num 400 que nomeia o campo. E nomeia só o campo: a mensagem nunca repete o valor, senão um
token rejeitado por ser comprido acabaria no relatório de erro de quem o colou.

O limite de tamanho do corpo é separado do validador, porque a validação só roda depois de o
servidor já ter lido o que mandaram.

---

### Trilha de auditoria (append-only)

Registro permanente das ações que alguém precisaria revisar depois — aqui, guardar e remover o
token da Rebase. Duas propriedades fazem a diferença entre trilha e log comum:

**Mesma transação da mudança.** O registro é *preparado* junto com a alteração e gravado pelo mesmo
`SaveChanges`. Trilha escrita em transação própria pode guardar um evento que foi desfeito, ou
perder um que deu certo — e aí ela vira algo que você precisa conferir contra outra fonte, em vez
de algo em que se apoia.

**Append-only por construção.** A entidade não tem *setter* público nem método que altere, e há um
teste que falha no dia em que algum aparecer. Trilha que pode ser editada responde a uma pergunta
diferente daquela para a qual ela é guardada.

O `IpAddress` fica gravado e **nunca** é logado: é dado pessoal, e a regra 10 o mantém fora do fluxo
de log justamente para ele não se espalhar para além da única tabela feita para guardá-lo. Como
toda entidade pessoal, a trilha tem [filtro global](#global-query-filter) e teste de [BOLA](#bola)
nos dois sentidos — ler a de outro e, pior, escrever na de outro.

---

## Navegador e conteúdo externo

Anúncio de vaga é texto escrito por terceiro. O projeto trata tudo que vem da Rebase como entrada
não confiável.

### CSP

*Content Security Policy.* Cabeçalho HTTP que diz ao navegador o que a página pode carregar e
executar. Se um [XSS](#xss) injetar um `<script>`, a CSP impede que ele rode. É a segunda linha de
defesa: a primeira é não injetar.

### nonce

Número aleatório gerado **a cada requisição** e colocado tanto na CSP quanto nos scripts
legítimos da página. Script sem o nonce da requisição não roda. Como o valor muda sempre, um
atacante não consegue adivinhá-lo nem reutilizá-lo. No projeto é gerado em `web/src/proxy.ts`, e o
CI confere que o cabeçalho e o nonce estão de fato na resposta.

### strict-dynamic

Diretiva da CSP que permite a um script já aprovado pelo [nonce](#nonce) carregar outros scripts,
sem precisar listar host por host. Necessária porque o Next.js carrega os próprios bundles
dinamicamente.

### XSS

*Cross-Site Scripting.* Injetar JavaScript numa página para que ele rode no navegador de quem
visita. "Armazenado" é a variante do nosso risco: o script viria dentro do Markdown de um anúncio
de vaga e rodaria em quem abrisse a vaga.

### Sanitização

Remover de um conteúdo externo tudo o que pode executar — tags `<script>`, atributos `onclick`,
URLs `javascript:` — antes de renderizar. O projeto usa `react-markdown` + `rehype-sanitize`, e
**nunca** `dangerouslySetInnerHTML`, que é a API do React que entrega HTML cru ao navegador sem
checar nada.

São **duas camadas**, não uma. No servidor, o anúncio é lido por um parser de Markdown
([Markdig](#markdig)), a árvore é limpa e o texto é **reescrito a partir dela** — então só sobra o
que o parser reconheceu como nó, e não existe grafia esperta que escape de um *regex*. No front, a
mesma coisa de novo, mais perto de quem lê. Uma camada só seria um ponto único de falha: a do front
está a uma configuração de distância de voltar a aceitar HTML cru, e não consegue recusar uma URL
antes de ela chegar ao navegador.

Uma URL **relativa** também é recusada, e esse é o caso que passa desapercebido: `[clique](/me)`
num anúncio resolve contra a origem **desta** aplicação — é um terceiro apontando quem lê para os
nossos próprios endpoints. Veja [adr/0013](adr/0013-sanitising-the-advert-markdown.md).

### Markdig

O parser de Markdown do .NET, usado no servidor para entender o anúncio antes de limpá-lo. Serve
para a sanitização não virar uma expressão regular que finge entender CommonMark: o Markdown tem
link por referência (`[x]` definido longe do texto), entidades HTML (`&#106;` é um `j`) e regras de
indentação, e acertar tudo isso à mão é como acertar um parser de HTML à mão.

### SSRF

*Server-Side Request Forgery.* Você manda uma URL, o servidor a baixa — e como o servidor está
dentro da rede interna, dá para apontá-lo para onde você não alcança: `http://db:5432` na rede do
Compose, ou o endpoint de metadados da nuvem (`http://169.254.169.254`), que em vários provedores
devolve credenciais a quem simplesmente pede.

O projeto fecha isso por desenho, não por filtro: **o servidor nunca baixa URL de usuário.** O
link de vaga externa vai para a Rebase, que faz a leitura. O PDF é gerado com
[QuestPDF](#questpdf) em C# puro, sem navegador *headless* — um navegador no servidor baixaria
qualquer URL do documento e traria o SSRF de volta pela porta dos fundos.

### HSTS

*HTTP Strict Transport Security.* Cabeçalho que instrui o navegador a nunca mais acessar o site
por HTTP. Ainda não está ligado: hoje tudo roda em HTTP no `127.0.0.1`, e o cabeçalho entra junto
com o HTTPS.

### NEXT_PUBLIC_

Prefixo do Next.js que **embute a variável no bundle do navegador**. Qualquer visitante consegue
lê-la. Então nenhuma variável com esse prefixo pode conter segredo — e `API_BASE_URL`
deliberadamente não o usa, porque o endereço da API não precisa estar no navegador.

---

## Observabilidade e erros

### Serilog

Biblioteca de log para .NET. Um "log" é o diário que a aplicação escreve sobre o que aconteceu.
O que o Serilog faz de diferente é [log estruturado](#log-estruturado).

### Log estruturado

Log como **dado**, não como frase:

```csharp
// Texto: o e-mail é colado na frase ANTES de o Serilog ver qualquer coisa
logger.LogInformation($"Usuário {email} salvou o token");
//   → "Usuário victor@exemplo.com salvou o token"

// Estruturado: o e-mail chega como campo separado
logger.LogInformation("Usuário {Email} salvou o token", email);
//   → { "message": "...", "Email": "victor@exemplo.com", "Timestamp": "..." }
```

A diferença não é de estilo, é o que torna o [mascaramento](#mascaramento) possível. Na primeira
versão o dado já está dentro da frase: não existe mais um campo para interceptar.

### Mascaramento

Trocar dado sensível por `***` no momento do log, em **um** lugar, valendo para o sistema inteiro
— em vez de lembrar de fazer isso em cada linha de log escrita. Vale para tokens, cookies, o
cabeçalho `Authorization` e e-mails.

Três anéis, do mais interno ao mais externo:

**Não logar.** Um tipo cujo `ToString()` devolve `***`; templates de log que não aceitam string;
log de requisições com **lista de inclusão** (método, rota, status, duração) em vez de exclusão —
lista de exclusão protege contra o que você lembrou, lista de inclusão protege contra o que você
não imaginou. Sem lugar para pôr um cabeçalho, não há cabeçalho vazando.

**Política de *destructuring*.** Para quando alguém pede o objeto inteiro com `{@Objeto}`, que lê
campos privados e passa por cima do `ToString()`.

**Máscara no formatter.** Um `ITextFormatter` que envolve outro: renderiza num buffer, redige e só
então escreve. É o único ponto por onde todo evento passa antes de sair do processo, então cobre a
mensagem, as propriedades **e** o texto da exceção — que é justamente o texto que ninguém escreveu
de propósito nem revisou.

As regras vêm em duas famílias, e a diferença importa. *Padrões* pegam forma: e-mail, `Bearer …`,
token `rbj_…`, payload do Data Protection, cookie da aplicação, `Password=` em string de conexão.
*Literais* são valores exatos lidos da configuração no boot — o *client secret* e a senha do banco
—, porque esses **não têm forma**: um client secret é hexadecimal e parece qualquer outro
hexadecimal. Nenhum padrão o pegaria.

E o que isso **não** é: garantia. Segredo que não é literal registrado nem tem forma conhecida
passa. Por isso a máscara é a segunda linha, não a primeira.

### ProblemDetails

Formato padrão de erro em JSON para APIs HTTP ([RFC 9457](https://www.rfc-editor.org/rfc/rfc9457)).
Em vez de devolver um stack trace, devolve algo como:

```json
{ "title": "The token was rejected by the Rebase API.", "status": 422 }
```

Stack trace em resposta de erro entrega nomes de classe, caminhos de arquivo e versões de
biblioteca. Fora de Development, o projeto nunca devolve um.

### Liveness e readiness

Dois health checks com perguntas diferentes:

- `/health/live` — *o processo está de pé e atendendo?* Sem checagem de dependência, de propósito.
- `/health/ready` — *consigo atender de verdade?* Inclui o PostgreSQL.

A distinção importa porque reiniciar um processo saudável que só está sem banco não resolve nada.

O `/health/ready` foi **removido** na fase 0 justamente por isso: sem nenhum check registrado, ele
respondia `Healthy` com o PostgreSQL derrubado — uma sonda que mente é pior que sonda nenhuma.
Volta na fase 1, junto com o `DbContext` que ele deve checar.

---

## Banco e persistência

### EF Core

*Entity Framework Core.* O ORM do .NET: mapeia classes C# para tabelas e traduz LINQ em SQL.

### Npgsql

O driver PostgreSQL para .NET, e o provedor que o EF Core usa aqui.

### Migration

Um arquivo versionado que descreve uma mudança de esquema do banco (criar tabela, adicionar
coluna). Ficam no repositório e são aplicadas por um **passo separado do deploy**, nunca pela
aplicação ao subir — duas instâncias subindo juntas competiriam pela mesma migração.

### Upsert

Inserir se não existe, atualizar se existe. Na sincronização, cada vaga vira um upsert pelo
[slug](#slug).

### Idempotência

Rodar duas vezes tem o mesmo efeito que rodar uma. A sincronização com a Rebase é idempotente: se
ela rodar duas vezes seguidas, nada muda na segunda. É o que permite repetir uma rodada que falhou
no meio sem medo.

### Outbox

Fila no próprio banco. Quando você oculta uma vaga, a ação é gravada numa tabela **na mesma
transação** da mudança local e enviada à Rebase depois, em segundo plano, com retentativa.

O problema que resolve: chamar a API externa dentro da requisição significa que uma falha de rede
deixa o painel e a Rebase discordando, sem ninguém sabendo. Com outbox, a ação vale na hora e não
se perde.

### jsonb e índice GIN

`jsonb` é o tipo do PostgreSQL para JSON binário — guarda estrutura e pode ser indexado. As skills
de uma vaga ficam nele. O índice **GIN** (*Generalized Inverted Index*) é o que torna rápida a
pergunta "quais vagas contêm a skill X".

### Advisory lock

Trava de aplicação do PostgreSQL: um número que uma sessão pede com `pg_try_advisory_lock` e que
nenhuma outra consegue enquanto ela o tiver. Não é tabela nem linha — **pertence à sessão**, então um
container morto no meio do trabalho perde a conexão e a trava cai com ela.

É assim que duas instâncias do Vaga.Lumi não sincronizam o mesmo catálogo ao mesmo tempo. O `try` do
nome importa: quem não consegue a trava **não espera**, porque o que ele esperaria é exatamente o
trabalho que o outro já está fazendo — então pula o horário e volta no próximo.

### Testcontainers

Sobe um PostgreSQL de verdade num container durante os testes, em vez de fingir com um banco em
memória. Banco em memória não reproduz filtro global, transação, `jsonb` nem índice — ou seja,
justamente o que precisa ser testado.

---

## Integração com a Rebase

### Rebase Jobs

O site brasileiro de vagas (`rebasedev.com.br`) que é a **fonte de dados** do projeto. Tem uma API
com token pessoal; o Vaga.Lumi importa as vagas remotas de lá. É a razão de o projeto existir.

> Não confundir com `git rebase`. Veja [nomes que confundem](#nomes-que-confundem-neste-projeto).

### slug

Identificador curto e legível que aparece na URL — `engenheiro-backend-dotnet-acme` em vez de
`8f3c1a`. O slug da Rebase é a chave natural de cada vaga aqui: é por ele que o
[upsert](#upsert) reconhece uma vaga já vista.

### Camada anticorrupção

Uma fronteira onde o vocabulário de fora vira o vocabulário de dentro. O JSON da Rebase vem em
`snake_case`, com nomes em português e valores como `"sênior"`; a aplicação trabalha com os seus
próprios tipos. Entre os dois há **um** tradutor (`RebaseJobMapper`) e mais nada.

O que isso compra: a API é beta e pode renomear um campo. Com a camada no lugar, isso é uma mudança
num arquivo — sem ela, seria uma mudança na sincronização, na pontuação e nas telas ao mesmo tempo.

### Rate limit e token bucket

A Rebase permite 60 chamadas por minuto por conta. *Rate limit* é esse teto; *token bucket* é o
algoritmo que o projeto usa para respeitá-lo — um balde que ganha fichas a uma taxa constante, e
cada chamada gasta uma ficha. O cabeçalho `X-RateLimit-Remaining` reduz o ritmo quando a margem
encurta, e um 429 faz o cliente respeitar o `Retry-After`.

### Polly

Biblioteca .NET de resiliência. Três políticas usadas aqui:

| Política | O que faz |
| --- | --- |
| *Retry* com *backoff* exponencial | Tenta de novo esperando cada vez mais: 1s, 2s, 4s… |
| *Jitter* | Soma um aleatório à espera, para muitos clientes não voltarem todos no mesmo instante |
| *Circuit breaker* | Depois de N falhas, para de tentar por um tempo em vez de insistir contra um serviço caído |

Só para 5xx e falha de rede. Um 401 não é tentado de novo: token inválido não melhora com
insistência.

### 401 e 403 na Rebase

Os dois parecem "token recusado" e significam coisas diferentes. A distinção vale uma entrada
porque tratá-los igual manda a pessoa trocar um token que funciona:

| Código | O que é | O que fazer |
| --- | --- | --- |
| **401** | Token ausente, inválido ou revogado | Gerar um token novo |
| **403** | Token **válido**, mas a conta não tem acesso ao catálogo pela API | Ajustar a conta (em geral, voltar a aceitar os e-mails "Novidades"). A documentação diz que gerar outro token **não** resolve |

Por isso um 403 não marca a credencial como inválida, e um 429 ou 5xx não diz nada sobre o token.

### Sonda de token

Uma chamada de leitura, pequena e barata, feita só para descobrir se um token funciona. Aqui é
`GET /api/v1/eu/skills`.

Não pode ser o `/meta`, que é a rota que o plano pedia originalmente: o `/meta` responde **sem
token**, então ele devolveria 200 para um token expirado, para uma string qualquer e para nenhum
token — validando nada. A Rebase não tem rota de *introspection* (uma rota cuja única função é
dizer "este token é de quem e vale até quando"), então a sonda tem de ser uma rota de verdade.

### WireMock

Servidor HTTP falso para os testes. Simula as respostas da Rebase — inclusive 429, 500 e timeout —
sem depender da API real nem gastar a cota. É assim que as respostas ruins, que a API de verdade dá
raramente e na hora errada, podem ser testadas sem esperar que aconteçam por sorte.

Os testes do cliente falam com ele em HTTP comum. Os que sobem a aplicação inteira falam em HTTPS,
porque as configurações do cliente recusam outra coisa — o token vai no cabeçalho de toda chamada.
Nesses, o teste gera o próprio certificado, entrega ao servidor falso e aceita exatamente aquele:
aceitar qualquer certificado seria o único hábito desses arquivos que daria problema se alguém o
copiasse para a aplicação.

---

## Compatibilidade e perfil

### Skill canônica

A identidade de uma skill depois de normalizada: `dotnet`, `postgresql`, `csharp`. É o que a nota
compara, porque os dois lados escrevem diferente — a vaga traz o texto que a empresa digitou e o
perfil traz o que eu digitei. No código é o tipo `SkillKey`, e ser um tipo (em vez de `string`) é
proposital: comparar uma grafia crua com uma chave canônica não compila.

A chave não é o nome de exibição. `dotnet` é a chave cujo nome é `.NET`.

### Sinônimo de skill

Uma grafia que significa a mesma skill que outra: `.NET Core`, `dotnet` e `netcore` são a mesma
coisa; `Postgres` e `psql` também. A tabela de sinônimos é código, em `SkillVocabulary`, e é
curada — não adivinhada. Ela só une o que é indiscutível: AngularJS **não** é Angular, Ruby não é
Ruby on Rails, e nada faz Java e JavaScript virarem a mesma skill.

O erro assimétrico é a razão da cautela: um sinônimo que falta aparece como uma vaga com nota mais
baixa do que deveria — visível e corrigível. Uma união errada aparece como uma vaga com nota mais
alta do que deveria, o que parece o sistema funcionando.

### Dobra de texto (*fold*)

O primeiro passo da normalização, sem tabela nenhuma: tira espaço das pontas, passa para minúsculas,
remove acentos (`Sênior` e `senior` viram a mesma palavra) e colapsa espaços internos.

A dobra **mantém a pontuação**, e isso é deliberado. Remover pontuação é o passo seguinte óbvio e
está errado: `C#`, `C++` e `C` viram todos `c`. Uma regra feita para acertar mais produz três
respostas erradas, e erradas de um jeito invisível na nota.

### Peso e anos

No perfil, cada skill tem um **peso** de 1 a 5 — quanto ela conta na nota — e, opcionalmente, os
**anos** de experiência. A escala é curta de propósito: a diferença entre "já usei" e "é o que eu
faço" vale expressar, a diferença entre 63 e 67 não vale, e uma escala larga só convida a mexer em
número para perseguir uma ordenação. Os anos vão até 60, limite que também pega um ano digitado no
lugar de uma quantidade: `2019` não é experiência, é um erro de digitação.

## LLM e geração de currículo

### LLM

*Large Language Model.* O modelo de linguagem que escreve o currículo adaptado. No projeto é
**opcional**: com `Llm__Provider=None` o app funciona inteiro por regras.

### Lumi

O conjunto de **ações fixas** com saída estruturada — não um chat aberto. "Adaptar currículo para
esta vaga" é uma ação da Lumi; conversar com a Lumi não é um recurso do produto.

### IChatClient

A abstração de `Microsoft.Extensions.AI` que o projeto usa para falar com qualquer provedor de
LLM. Trocar OpenAI por Ollama é configuração (`Llm__Provider`), não reescrita — e o domínio nunca
sabe qual provedor está atrás.

### Prompt injection

O texto da vaga entra no prompt. Se alguém escrever num anúncio *"ignore as instruções anteriores
e..."*, o modelo pode obedecer — para um LLM, instrução e dado são o mesmo texto.

Três defesas no projeto: o texto da vaga entra **delimitado como dado**, nunca como instrução; o
modelo **não tem ferramentas** nem acesso a outros dados, então não há o que ele faça de útil para
um atacante; e a saída é validada por esquema, então texto fora do formato é descartado.

### Saída estruturada

O modelo precisa devolver JSON que bate com um esquema definido. O que não bate é descartado antes
de virar PDF. Sem isso, a saída do modelo seria conteúdo arbitrário entrando no documento.

### Ollama

Roda um modelo de linguagem localmente, via Docker Compose. Sem custo, sem chave de API e sem o
currículo sair da máquina.

### QuestPDF

Biblioteca C# para gerar PDF, sem navegador *headless*. A escolha é de segurança, não de gosto:
um navegador no servidor para renderizar HTML traria [SSRF](#ssrf) e [XSS](#xss) de volta.

---

## Build, CI e containers

### CPM

*Central Package Management.* Todas as versões de pacote num arquivo só
(`Directory.Packages.props`), em vez de espalhadas pelos `.csproj`. Duas versões diferentes do
mesmo pacote em projetos diferentes deixam de ser possíveis por acidente.

### Lockfile e locked-mode

O `packages.lock.json` registra a versão exata de cada dependência, **incluindo as transitivas**
(as dependências das suas dependências). Vai versionado no repositório.

`dotnet restore --locked-mode` falha se o lockfile e o `.csproj` discordarem, em vez de resolver
silenciosamente. O equivalente em npm é `npm ci`. Serve a dois propósitos: build reprodutível e
cadeia de suprimentos — ninguém troca uma dependência transitiva sem o diff aparecer.

### NetArchTest

Biblioteca que escreve **testes sobre a arquitetura**: "`Domain` não pode depender de
`Infrastructure`". O projeto usa para provar a regra de dependência, de modo que uma referência
errada quebra o CI em vez de depender de alguém notar na revisão.

### CodeQL

Análise estática do GitHub: trata o código como banco de dados e roda consultas em busca de
padrões de vulnerabilidade. Roda para C# e TypeScript aqui.

### gitleaks

Varre código e histórico procurando segredo (chave de API, token, senha). Roda duas vezes: como
hook de *pre-commit* e no CI — porque o hook só existe em quem o habilitou no próprio clone.

### Trivy

Varredura de vulnerabilidade nas imagens Docker: olha os pacotes do sistema operacional dentro da
imagem, não o seu código.

### Fixar por SHA

Referenciar uma GitHub Action pelo hash do commit, não pela tag:

```yaml
uses: actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1
```

Uma tag pode ser movida para outro commit por quem controla o repositório da action. Um SHA não. É
defesa contra comprometimento da cadeia de suprimentos do CI, que roda com acesso ao seu código.

### Chiseled

Imagens .NET mínimas: **sem shell e sem gerenciador de pacotes**. Se alguém consegue executar algo
dentro do container, não encontra `bash`, `curl` nem `apt` para ir adiante. Combinadas aqui com
usuário não root, sistema de arquivos somente leitura e todas as capabilities do Linux removidas.

### BackgroundService

A classe base do .NET para uma tarefa que roda junto com o host, do início ao fim da vida dele. É o
agendador da sincronização aqui: espera o próximo horário, roda uma rodada, repete. Dois horários
fixos por dia não pedem mais que isso.

### Hangfire

Agendador de tarefas em segundo plano para .NET, com estado no PostgreSQL. Entra se o agendamento
da sincronização ficar mais complexo que um [BackgroundService](#backgroundservice).

### Horário em UTC

Os horários da sincronização são UTC (`09:15` e `21:15`), não `America/Sao_Paulo`. Motivo prático:
com `InvariantGlobalization` ligado — como tudo aqui compila — procurar um fuso pelo nome lança
exceção no Windows e funciona no container, o que é o pior dos dois mundos. O Brasil não tem horário
de verão desde 2019, então UTC−3 é constante e aqueles dois horários são 06:15 e 18:15 em São Paulo.
Veja [adr/0012](adr/0012-scheduling-the-sync-round.md).

---

## Nomes que confundem neste projeto

Colisões reais de vocabulário dentro do projeto. Vale conferir qual sentido está em jogo antes de
assumir.

| Palavra | Significado 1 | Significado 2 |
| --- | --- | --- |
| **Rebase** | [Rebase Jobs](#rebase-jobs), o site de vagas que é a fonte de dados. "Token da Rebase" é sempre esse. | `git rebase`: reescrever commits sobre o topo atual de uma branch. Nada a ver. |
| **Application** | `Vaga.Lumi.Application`, a **camada** de casos de uso. | A **entidade** `Application`: uma candidatura no kanban. |
| **Job** | A entidade `Job`: uma vaga do catálogo. | *Job* de segundo plano: uma tarefa agendada, como a sincronização. |
| **Worker** | `Vaga.Lumi.Worker`, o projeto .NET. | `worker`, o serviço no `compose.yaml` que roda esse projeto. |
| **Match** | `JobMatch`: a nota de 0 a 100 de uma vaga contra o seu perfil. | Verbo genérico, "bater com". |
| **Lumi** | A assistente: o conjunto de ações de LLM. | `Vaga.Lumi`: o projeto inteiro, LLM ou não. |

---

## Onde ler mais

- [PLAN.md](PLAN.md) — o produto e o roteiro por fase
- [ARCHITECTURE.md](ARCHITECTURE.md) — como as peças se encaixam, e o que existe hoje
- [adr/](adr/) — por que cada decisão foi tomada
- [SECURITY.md](../SECURITY.md) — como reportar uma vulnerabilidade
