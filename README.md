# Vaga.Lumi

**Português** · [English](README.en.md)

[![CI](https://github.com/VFernandesz/vaga-lumi/actions/workflows/ci.yml/badge.svg)](https://github.com/VFernandesz/vaga-lumi/actions/workflows/ci.yml)
[![CodeQL](https://github.com/VFernandesz/vaga-lumi/actions/workflows/codeql.yml/badge.svg)](https://github.com/VFernandesz/vaga-lumi/actions/workflows/codeql.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

Um copiloto auto-hospedado para a busca de emprego de quem programa.

## O problema

Procurar vaga é um ciclo manual: abrir o site, reler os mesmos anúncios, adivinhar quais valem o
esforço, reescrever o currículo, perder o controle do que foi enviado e quando. A leitura é
repetitiva e a priorização é chute, então o tempo vai para a procura em vez de ir para
candidaturas bem feitas.

O Vaga.Lumi mantém o catálogo sincronizado, ordena as vagas pelas suas skills reais com uma nota
que você pode contestar, e acompanha cada candidatura até o fim.

## O que faz

- **Mantém o catálogo atualizado.** Sincroniza vagas remotas da API da
  [Rebase Jobs](https://rebasedev.com.br/jobs/) duas vezes por dia. Vaga encerrada continua no
  banco, então o seu histórico sobrevive.
- **Pontua todas as vagas, não esconde nenhuma.** Nota de 0 a 100 contra o seu perfil, usada só
  para ordenar e filtrar. Cada nota mostra o motivo: *tem C#, PostgreSQL · falta Go, Kafka*.
- **Acompanha as candidaturas.** Quadro com as cinco etapas da Rebase e o histórico de cada
  processo — o que mudou, quando, e o que você anotou.
- **Adapta o currículo por vaga.** O seu currículo base reorganizado para destacar o que o anúncio
  pede, exportado em PDF. Nunca inventa experiência.

**Lumi** é o conjunto de ações com IA. São opcionais: com `Llm__Provider=None` o app cai para
seleção por regras e funciona inteiro. Você traz a sua própria chave, ou roda um modelo local pelo
Ollama — o repositório não contém chave nenhuma e nunca usa a do autor.

## Status

**Em desenvolvimento inicial — o app ainda não faz nada de útil.** A fundação está pronta; as
funcionalidades acima, não. O [`docs/PLAN.md`](docs/PLAN.md) acompanha as seis fases.

| Fase 0 — fundação segura | |
| --- | --- |
| Repositório público com secret scanning e hook de pre-commit | pronto |
| Solução .NET 10 em camadas, com a regra de dependência testada | pronto |
| CI: build, testes, CodeQL, Dependabot, Actions fixadas por SHA | pronto |
| Docker Compose: api, worker, PostgreSQL, web | pronto |
| App Next.js, TypeScript estrito, CSP com nonce | pronto |

| Fase 1 — autenticação e credenciais | |
| --- | --- |
| Login OAuth com o GitHub, cookie BFF, antiforgery, lista de e-mails | pronto |
| Filtro global por `UserId` e teste de BOLA em toda entidade pessoal | pronto |
| Tela e endpoint do token da Rebase, validado antes de gravar e cifrado | pronto |
| Serilog com máscara de dados sensíveis | pronto |

| Fase 2 — sincronização | |
| --- | --- |
| Cliente tipado da Rebase com Polly, *rate limiter* e teto de resposta | pronto |
| Sincronização duas vezes ao dia, uma rodada por vez entre instâncias | pronto |
| Testes de integração contra um servidor falso: 401, 429, 5xx | pronto |
| Sanitização do Markdown do anúncio no servidor | pronto |

| Fase 3 — compatibilidade e lista de vagas | |
| --- | --- |
| Perfil com skills e pesos, com sinônimos normalizados | pronto |
| Cálculo da nota de compatibilidade, versionado e testado | pronto |
| Tela de vagas ordenada pela nota, com filtros na URL | pronto |
| Página da vaga com o anúncio sanitizado e o motivo da nota | pronto |
| Acompanhar e ocultar uma vaga, com a decisão guardada por usuário | pronto |
| *Outbox* que leva a ocultação para a Rebase, com repetição e *backoff* | pronto |

| Fase 4 — pipeline e currículo | |
| --- | --- |
| Quadro por etapa, com histórico de mudanças e notas | pronto |
| Levar a etapa para a Rebase, pelo mesmo *outbox* | pronto |
| Currículo base estruturado e versionado | pronto |
| Currículo adaptado por vaga, por regras, em PDF | pronto |
| *Rate limit* na geração: rajada por usuário e limite diário | pronto |
| Currículo adaptado por LLM, validado por esquema, com teto de custo | pronto |

As fases 0, 1 e 2 estão completas: dá para entrar, guardar o token, e o catálogo de vagas se
atualiza sozinho duas vezes ao dia, isolado por usuário. A Fase 3 está em andamento — o perfil de
skills com pesos já existe, grafias diferentes da mesma skill contam como uma (`.NET Core` e
`dotnet` são a mesma coisa), e cada vaga já tem uma nota de 0 a 100 contra o seu perfil, recalculada
quando o catálogo ou o perfil muda. A lista de vagas já mostra isso em tela, ordenada pela nota e
com os filtros na URL — a busca pode ser salva nos favoritos ou compartilhada —, e a página de cada
vaga abre o anúncio com a conta da nota à vista: cobertura das skills, ajuste por nível, ajuste por
contrato. Dá para seguir uma vaga e ocultar as que não interessam: ocultar tira a vaga da lista, não
do catálogo — a URL dela continua valendo e é lá que ela volta —, e a decisão é sua, invisível para
qualquer outra conta da instância. As vagas salvas viram processos num quadro de cinco etapas — Salva, Aplicada, Em processo, Com
oferta, Encerrada —, as mesmas da Rebase, para que nada se perca na tradução. Cada mudança e cada
nota ficam no histórico da vaga, com a data em que aconteceram (dá para anotar hoje uma conversa
de terça). As colunas vivas mostram primeiro quem está esperando há mais tempo, que é o que
costuma precisar de um empurrão; a encerrada mostra as mais recentes.

A etapa e a ocultação chegam ao painel da Rebase: uma fila no banco leva as duas em segundo plano,
em até meio minuto, com repetição e espera crescente — e, se não der, a tela diz em vez de fingir
que deu. A fila reconcilia em vez de repetir: uma vaga que passou por três colunas enquanto o
worker dormia vira uma chamada com a última delas. Encerrar um processo oculta a vaga na Rebase,
que é regra deles e não escolha nossa — então, se você não ocultou aqui, a mesma passada desoculta
de volta: quem decide ocultar é você. O histórico ainda é só daqui: uma nota é um evento, não um
estado, e entregar evento pede uma fila com outra forma. Tirar uma vaga da lista **não** apaga o
histórico daqui, aconteça o que acontecer lá. Falta isso.

O currículo base já existe, estruturado e versionado: cabeçalho, resumo, experiência, formação e
skills. As linhas de cada experiência são marcadas com as skills que elas comprovam, e é isso que
vai permitir escolher quais linhas entram no currículo de cada vaga — inclusive sem nenhum LLM.
Cada alteração vira uma versão nova e uma versão nunca muda: salvar sem editar nada não cria versão
nenhuma, a versão de ontem continua lá para ser lida, e mais à frente é ela que vai dizer de onde
saiu cada PDF. As datas são mês e ano, sem dia, porque é assim que se escreve currículo — fim em
branco quer dizer que você ainda está lá.

E dele já sai o currículo adaptado por vaga, em PDF. Na página da vaga, um botão pede; o worker
gera em segundo plano e a tela acompanha até o arquivo ficar pronto para baixar. Por enquanto é o
modo por regras, sem LLM: as linhas que comprovam skills da vaga sobem, as que falam só de outras
saem, e nada é reescrito — nenhuma experiência some e nenhuma frase é inventada. Cada geração fica
guardada com a versão do currículo de onde saiu, então "o que eu mandei para eles em março"
continua respondível. O PDF só é servido para quem o pediu, e há um limite por dia que diz quando
dá para pedir de novo. Emoji no currículo ainda não sai no PDF: a fonte não tem, e a geração falha
dizendo isso em vez de imprimir um quadradinho.

Com um modelo configurado, a página ganha um segundo botão, **Gerar com IA**. As regras escolhem
as linhas do mesmo jeito; o modelo só reescreve o texto delas no vocabulário da vaga, e o código
confere cada uma antes do PDF. Uma linha que traga um número (em algarismos ou por extenso) ou uma
tecnologia que o original não tinha volta ao texto que você escreveu, e a tela diz quantas foram reescritas. Ao modelo vão só
essas linhas, as skills da vaga e o anúncio como texto delimitado — nunca o seu nome, contato,
empresas, datas ou formação. O PDF nunca diz mais do que o currículo base.

Sem API nenhuma, há um terceiro botão, **Gerar com meu assistente**, sempre visível. A tela mostra
o texto pronto com um botão de copiar; você cola no assistente que já usa — Claude, ChatGPT ou
outro, numa assinatura comum de chat — e cola a resposta de volta. O servidor confere a resposta
exatamente como confere a de um modelo, e o PDF sai igual. Não precisa de chave e não custa nada no
servidor. Se a vaga ou o currículo mudar entre copiar e colar, a tela pede para copiar de novo, em
vez de imprimir linhas que não são mais as que foram enviadas. Uma resposta colada da conversa
errada, sobre outras linhas, é recusada na hora, sem gastar o limite do dia.

## Como é construído

```mermaid
flowchart TD
    Entry["Api · Worker<br/>HTTP e tarefas agendadas"]
    Infra["Infrastructure<br/>EF Core · cliente Rebase · LLM · armazenamento"]
    App["Application<br/>casos de uso e portas"]
    Domain["Domain<br/>entidades e regras · zero dependências"]

    Entry --> Infra
    Entry --> App
    Infra --> App
    App --> Domain

    classDef layer fill:#eef2ff,stroke:#4338ca,stroke-width:1px,color:#1e1b4b
    classDef core fill:#ecfdf5,stroke:#047857,stroke-width:2px,color:#064e3b
    class Entry,Infra,App layer
    class Domain core
```

As dependências apontam sempre para dentro, nunca para fora — é isso que torna as regras de
pontuação e de pipeline testáveis sem banco, sem servidor HTTP e sem a API da Rebase. E a regra
não é uma convenção que alguém precisa lembrar: testes de arquitetura verificam cada seta, e o CI
falha apontando o tipo culpado.

.NET 10 · ASP.NET Core · EF Core · PostgreSQL · Next.js · TypeScript · Docker Compose · Markdig · QuestPDF

O [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) tem o quadro completo — topologia de execução,
onde ficam os segredos, e o que cada projeto contém hoje contra o que vai conter. *(em inglês)*
O [`docs/GLOSSARY.md`](docs/GLOSSARY.md) define cada sigla e termo usado nestes documentos.

## Rodando localmente

Precisa de Docker. Para trabalhar fora dos containers, também do SDK do .NET 10 e do Node 22.13+.

```bash
cp .env.example .env     # a stack sobe com os placeholders; entrar exige um app do GitHub
docker compose up -d
```

Abra <http://127.0.0.1:3000>. A página mostra se consegue alcançar a API, e o navegador alcança
uma única origem: o que vai para `/api/*` é repassado à API pelo servidor, e o endereço dela nunca
chega ao navegador. Depois de entrar, *Configurações* é onde se cola o token da Rebase.

**Para conseguir entrar**, crie um app OAuth no GitHub (*Settings → Developer settings → OAuth
Apps*) com a callback `http://localhost:3000/api/auth/callback`, e preencha no `.env`:

| Variável | O que é |
| --- | --- |
| `GITHUB_CLIENT_ID` | O *client id* do app |
| `GITHUB_CLIENT_SECRET` | O *client secret*. Nunca vai para o repositório |
| `ALLOWED_EMAIL` | O único e-mail que pode entrar. Precisa estar **verificado** na conta do GitHub |

Sem as três a API nem sobe, de propósito: não há valor padrão para credencial.

**Para gerar com IA** (opcional), escolha um provedor no `.env`. Sem isso o botão nem aparece e o
modo por regras continua funcionando.

| Variável | O que é |
| --- | --- |
| `LLM_PROVIDER` | `None` (padrão), `Ollama`, `OpenAI`, `Anthropic` ou `Gemini` |
| `LLM_MODEL` | O modelo, por exemplo `llama3.1:8b`, `gpt-4o-mini`, `claude-opus-5-5` ou `gemini-2.5-flash`. Não há padrão |
| `LLM_API_KEY` | A chave do provedor, para OpenAI, Anthropic e Gemini. Nunca vai para o repositório nem para o navegador |
| `LLM_ENDPOINT` | O endereço do Ollama, ou de um serviço compatível com a API da OpenAI |
| `LLM_TIMEOUT` | Quanto uma chamada pode levar, em `hh:mm:ss` (padrão `00:01:30`, máximo 10 minutos) |
| `LLM_DAILY_TOKEN_LIMIT` | Teto de tokens por pessoa em 24 horas (padrão 200.000) |

As chamadas são cobradas de quem é dono da chave, e o teto existe para proteger essa conta: de um
bug que repita chamadas, de outras pessoas da instância e de uma sessão roubada. Acima dele, o
pedido é recusado antes de entrar na fila, com a hora em que dá para pedir de novo. Ollama roda
local, sem chave e sem o currículo sair da máquina.

> **Gemini na cota gratuita:** pelos [termos da API do Gemini](https://ai.google.dev/gemini/terms),
> o que é enviado sem faturamento ativo pode ser usado pelo Google para melhorar os produtos dele, e
> revisores humanos podem ler prompts e respostas. O prompt leva linhas do seu currículo. Use a cota
> gratuita só com dados de teste; com um currículo de verdade, use um projeto com faturamento.

**Modelo local pelo Compose.** O profile `ollama` sobe o Ollama junto com o resto, sem custo e sem
chave. No `.env`:

```
LLM_PROVIDER=Ollama
LLM_MODEL=llama3.1:8b
LLM_ENDPOINT=http://ollama:11434
LLM_TIMEOUT=00:03:00
```

E então `docker compose --profile ollama up -d`. Com placa NVIDIA, some o arquivo da GPU:
`docker compose -f compose.yaml -f compose.gpu.yaml --profile ollama up -d`.

O tempo maior é por causa da carga do modelo. Numa RTX 3060 de 8 GB, o `llama3.1:8b` responde em
2 a 3 s quando já está na GPU, mas carregar levou 40 s, e quase 2 minutos na primeira vez depois de
ligar o computador. O Ollama descarrega o modelo após 5 minutos sem uso, e com o padrão de 90 s a
primeira geração do dia falharia. Sem GPU também funciona, só que bem mais devagar: use um modelo
menor ou um `LLM_TIMEOUT` maior (no máximo 10 minutos).

Na primeira subida, um serviço de uso único baixa o modelo (cerca de 5 GB para o `llama3.1:8b`).
Nas seguintes, ele vê que o modelo já está lá e não precisa de internet. O Ollama roda sem root,
não publica porta e fica numa rede sem saída para a internet: quem lê o currículo não tem como
mandá-lo para fora.

`docker compose down` derruba. Fora dos containers: `dotnet build`, `dotnet test`,
`dotnet run --project src/Vaga.Lumi.Api` e `cd web && npm ci && npm run dev`.

## Segurança

O repositório é público e o código é o que as pessoas leem, então segurança não podia ser uma fase
final. Os controles abaixo existem hoje, não são promessa de roteiro:

**Segredos.** Nada além do `.env.example` com placeholders. Três camadas independentes protegem
isso: gitleaks como hook de pre-commit, gitleaks de novo no CI (o hook só roda em clones que o
habilitaram) e o secret scanning do GitHub com push protection.

**Containers.** Os dois serviços .NET rodam a partir de imagens chiseled — sem shell, sem
gerenciador de pacotes — como usuário não-root, com filesystem somente leitura e todas as
capabilities do Linux removidas; o web roda sob as mesmas restrições. O PostgreSQL não publica porta
e só é alcançável pela rede do Compose; web e API escutam em `127.0.0.1`. O CI sobe a stack a cada
pull request e **falha** se a porta do banco aparecer no host.

**No navegador.** CSP com nonce por requisição e `strict-dynamic`, então um `<script>` injetado não
executa nem se chegar ao HTML. O CI verifica que o cabeçalho e o nonce existem de verdade. A página
nunca usa `dangerouslySetInnerHTML`, e o endereço da API não vai para o bundle do navegador.

**Cadeia de suprimentos.** Lockfiles versionados nos dois lados — `packages.lock.json` no .NET e
`package-lock.json` no web — e o CI instala em modo travado nos dois. O restore do NuGet está preso
a uma única fonte, com mapeamento por pacote. Uma vulnerabilidade conhecida em dependência direta
*ou* transitiva quebra o build. As GitHub Actions são fixadas por SHA de commit, porque tag pode ser
movida e SHA não.

**Sessão.** Login com GitHub, sem senha própria — não há senha aqui para vazar. Só um e-mail
**verificado** e que esteja na lista de permitidos entra: qualquer pessoa pode adicionar um endereço
a uma conta do GitHub, mas só quem recebe o e-mail consegue verificá-lo. A sessão é um cookie
`HttpOnly` que carrega apenas uma chave; o ticket fica no servidor, então sair encerra a sessão
mesmo para quem tenha copiado o cookie — o que o cookie padrão do ASP.NET Core não faz. Toda
requisição que altera estado exige antiforgery, verificado por um filtro explícito e não só pelo
middleware.

**Dados pessoais.** Toda entidade pessoal é filtrada por `UserId` num filtro global do EF Core, e
a escrita tem a sua própria guarda: sem usuário autenticado nada é gravado, e ninguém altera ou
apaga a linha de outro. Testes contra um PostgreSQL de verdade provam as duas metades. O caso que
vazaria em silêncio tem teste próprio: um filtro que capturasse o id do usuário em vez de lê-lo por
consulta passaria no teste óbvio e serviria os dados do primeiro usuário a todos os seguintes.

**O token da Rebase.** Validado numa rota que exige token antes de ser gravado, cifrado com ASP.NET
Data Protection e nunca devolvido pela API — não existe caminho de código que o leia de volta para
quem chama. A tela diz se há token guardado e quando ele funcionou pela última vez, e isso é tudo
que ela recebe: nem o token, nem um prefixo dele. As chaves ficam num volume, não na imagem nem no
banco. O que isso protege, dito sem exagero: um dump do banco ou um backup vazado, não uma máquina
já comprometida.

**O PDF do currículo.** Gerado em C# com QuestPDF, sem navegador por trás: nada num currículo
consegue fazer o servidor buscar uma URL ou rodar um script, porque nada ali é interpretado — só
texto desenhado. O arquivo fica num volume e só sai pela API, depois de conferir o dono pela linha
que o nomeia; o caminho nunca vem da requisição, e o de outra pessoa responde 404, igual a um que
não existe.

**Trilha de auditoria.** Guardar, trocar e remover o token ficam registrados — com o endereço de
onde veio a requisição, gravado e nunca logado. O registro entra na mesma transação da mudança, de
modo que não existe alteração sem rastro nem rastro de alteração desfeita, e a tabela é
*append-only* por construção. Ela é pessoal como as outras: filtro por `UserId` e teste provando
que ninguém lê nem escreve na trilha de outro.

**Modelo de linguagem.** O anúncio é texto de um estranho e entra no prompt como dado, já sanitizado
como na página da vaga, entre delimitadores que o próprio anúncio não consegue fechar. O modelo não tem ferramentas, e a resposta
só vale se casar com um esquema JSON estrito. Mesmo assim o código não confia nela: cada linha é
conferida contra o original, e números ou tecnologias novos são descartados. Sem retentativa
automática, saída limitada por chamada e teto diário por pessoa; nem o prompt, nem o anúncio, nem a
resposta, nem a chave vão para o log. No modo com o seu assistente, só o envoltório da resposta é
perdoado (o bloco ```json ou uma frase em volta): o JSON passa pela mesma leitura estrita e pela
mesma conferência, e a resposta colada só fica guardada até a geração terminar.

**Logs.** Serilog nos dois processos, e a máscara fica num `ITextFormatter` que envolve outro:
é o único ponto por onde todo evento passa antes de sair do processo, então ela cobre a mensagem,
as propriedades **e** o texto da exceção — justamente o texto que ninguém escreveu de propósito nem
revisou. Duas famílias de regra: padrões para o que tem forma (e-mail, `Bearer`, token da Rebase,
cookie de sessão) e literais lidos da configuração no boot para o que não tem forma nenhuma (o
*client secret* é hexadecimal e parece qualquer outro). O log de requisições é lista de inclusão:
método, rota, status e duração, sem lugar para pôr um cabeçalho ou uma *query string*. Dito sem
exagero: máscara é a segunda linha. A primeira é não logar o valor.

**A `main` é protegida.** Pull request obrigatório, seis checks verdes, história linear, sem
force-push.

Canal de reporte no [`SECURITY.md`](SECURITY.md).

## Licença

[MIT](LICENSE)
