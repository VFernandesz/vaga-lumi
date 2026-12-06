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
- **Acompanha as candidaturas.** Kanban com histórico de estágios, sincronizado com a sua lista
  na Rebase.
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

A Fase 0 está completa. A Fase 1 está quase lá: já dá para entrar com o GitHub, o escopo por
`UserId` vale para toda entidade pessoal, e o token da Rebase se salva por uma tela, validado antes
de ser gravado e cifrado em repouso. Falta a máscara de dados sensíveis no log.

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

.NET 10 · ASP.NET Core · EF Core · PostgreSQL · Next.js · TypeScript · Docker Compose · QuestPDF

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

**Trilha de auditoria.** Guardar, trocar e remover o token ficam registrados — com o endereço de
onde veio a requisição, gravado e nunca logado. O registro entra na mesma transação da mudança, de
modo que não existe alteração sem rastro nem rastro de alteração desfeita, e a tabela é
*append-only* por construção. Ela é pessoal como as outras: filtro por `UserId` e teste provando
que ninguém lê nem escreve na trilha de outro.

**A `main` é protegida.** Pull request obrigatório, seis checks verdes, história linear, sem
force-push.

Canal de reporte no [`SECURITY.md`](SECURITY.md).

## Licença

[MIT](LICENSE)
