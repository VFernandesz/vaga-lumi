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
| Docker Compose: api, worker, PostgreSQL | pronto |
| App Next.js | ainda não |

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

## Rodando localmente

Precisa de Docker e do SDK do .NET 10.

```bash
cp .env.example .env     # os placeholders já servem para rodar local
docker compose up -d
curl http://127.0.0.1:8080/health/live
```

`docker compose down` derruba. Para trabalhar fora dos containers: `dotnet build`, `dotnet test`,
`dotnet run --project src/Vaga.Lumi.Api`.

## Segurança

O repositório é público e o código é o que as pessoas leem, então segurança não podia ser uma fase
final. Os controles abaixo existem hoje, não são promessa de roteiro:

**Segredos.** Nada além do `.env.example` com placeholders. Três camadas independentes protegem
isso: gitleaks como hook de pre-commit, gitleaks de novo no CI (o hook só roda em clones que o
habilitaram) e o secret scanning do GitHub com push protection.

**Containers.** Os dois serviços .NET rodam a partir de imagens chiseled — sem shell, sem
gerenciador de pacotes — como usuário não-root, com filesystem somente leitura e todas as
capabilities do Linux removidas. O PostgreSQL não publica porta e só é alcançável pela rede do
Compose; a API escuta em `127.0.0.1`. O CI sobe a stack a cada pull request e **falha** se a porta
do banco aparecer no host.

**Cadeia de suprimentos.** Lockfiles versionados e o CI restaura em modo travado. O restore está
preso a uma única fonte, com mapeamento por pacote. Uma vulnerabilidade conhecida em dependência
direta *ou* transitiva quebra o build. As GitHub Actions são fixadas por SHA de commit, porque tag
pode ser movida e SHA não.

**A `main` é protegida.** Pull request obrigatório, quatro checks verdes, história linear, sem
force-push.

Chegam junto com a autenticação: o token da Rebase cifrado em repouso e nunca devolvido pela API,
filtro global por `UserId` em toda entidade pessoal, e um teste provando que um usuário não lê o
dado de outro. Canal de reporte no [`SECURITY.md`](SECURITY.md).

## Licença

[MIT](LICENSE)
