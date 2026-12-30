# Ani-Sync: painel AniList no Jellyfin

Este fork adiciona um **painel do AniList dentro do Jellyfin Web**. Ele aparece na página de séries, temporadas, episódios e filmes.

## Funcionalidades

| Recurso | Onde |
|---|---|
| ⭐ Dar nota no formato que você usa no AniList (5 estrelas, 10 pontos, 10.0 decimal, 100 pontos ou 3 carinhas) | Página do item → faixa "AniList" → diálogo |
| Mudar status (Assistindo, Planejado, Completo, Reassistindo, Pausado, Dropado) | Diálogo |
| Editar progresso (botão +1), número de vezes reassistido, notas e privacidade | Diálogo |
| Ver a sua nota, o status, o progresso e a **média do AniList** direto na página | Faixa abaixo dos botões |
| "Adicionar a Planejado" e "Remover da lista" | Diálogo |
| 🎉 Pop-up pedindo nota quando o Ani-Sync marca um anime como **Completo** | Qualquer tela do Jellyfin Web |
| 🔗 Corrigir manualmente qual anime do AniList está ligado a uma série/temporada/filme (só admin). **O sync automático também usa esse vínculo.** | Diálogo → "Alterar" |

As datas de início e de conclusão são preenchidas automaticamente com a data de hoje quando fizer sentido. Se você escolher "Completo", o progresso passa a ser o total de episódios.

## Instalação

1. Pare o Jellyfin.
2. Substitua a pasta do Ani-Sync em `<config do jellyfin>/plugins/` (algo como `Ani-Sync_4.7.0.0`) pela pasta `dist/Ani-Sync_4.8.0.0` deste repositório. Ela contém o `jellyfin-ani-sync.dll` e o `meta.json`.
   - Sua configuração e seus tokens ficam em `plugins/configurations/jellyfin-ani-sync.xml` e **não são perdidos**.
3. **Para o painel aparecer sozinho no Jellyfin Web**, instale também o plugin [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation). Ele injeta o script em memória, sem alterar arquivos do disco, então funciona no NixOS e no Docker.
   - **Alternativa:** se você usa um plugin de "JavaScript Injector" (ou outro jeito de adicionar JS customizado), adicione:
     ```js
     const s = document.createElement('script'); s.src = '../AniSync/AniList/ClientScript'; document.head.appendChild(s);
     ```
4. Inicie o Jellyfin e dê um refresh forçado no navegador (Ctrl+Shift+R).

A conta do AniList é a mesma que você já autenticou no Ani-Sync. Se o painel não aparecer, confirme que o seu usuário está autenticado no AniList na página de configuração do Ani-Sync.

## Como o anime é identificado

Os métodos são tentados nesta ordem (a origem aparece no diálogo para admins):

1. **manual**: vínculo feito por você no diálogo.
2. **metadados**: ID do AniList gravado pelo provedor de metadados (temporada, ou série no caso da temporada 1).
3. **AniDB**: AniDB/TVDB → anime-lists → servidor ARM (o mesmo caminho do sync).
4. **busca por título**: primeiro resultado do AniList. Para a temporada N, segue a cadeia de sequências N-1 vezes.

Se a identificação estiver errada, abra o diálogo e clique em **Alterar**, busque o anime certo e clique nele. Na página de um episódio ou de uma temporada, o vínculo vale para a **temporada**. Na página da série, vale para a temporada 1. Num filme, vale para o filme.

## API (para quem quiser integrar)

Todas as rotas exigem login no Jellyfin e agem em nome do usuário logado:

- `GET  /AniSync/AniList/Item/{itemId}[?refresh=true]`: resolve o item e retorna anime + entrada da lista + formato de nota
- `GET  /AniSync/AniList/Media/{aniListId}`
- `POST /AniSync/AniList/Entry`: `{ mediaId, status?, score?, progress?, repeat?, notes?, private?, startedAt?, completedAt? }`
- `DELETE /AniSync/AniList/Entry/{entryId}`
- `GET  /AniSync/AniList/Search?query=`
- `POST /AniSync/AniList/Mapping` `{ itemId, aniListId, title? }` (admin) / `DELETE /AniSync/AniList/Mapping/{itemId}` (admin)
- `GET  /AniSync/AniList/Prompts`: pedidos de nota pendentes (são consumidos ao ler)
- `GET  /AniSync/AniList/ClientScript`: o script do painel (anônimo)

Para desativar o painel, defina `<enableAniListWebUi>false</enableAniListWebUi>` no XML de configuração.

## Limitações

- Os apps nativos (Android TV, Swiftfin, Findroid, Kodi etc.) não carregam scripts de plugins. O painel funciona no **Jellyfin Web** e nos apps que usam o web client por dentro (Jellyfin Media Player e o app Android padrão).
- O pop-up de nota aparece em até ~30 s depois que o sync marca o anime como completo. Ele só aparece se o anime ainda não tiver nota, e pode ser desligado no próprio diálogo.

## Compilar

```bash
nix shell nixpkgs#dotnet-sdk_10 -c dotnet build jellyfin-ani-sync/jellyfin-ani-sync.csproj -c Release
# saída: jellyfin-ani-sync/bin/Release/net10.0/jellyfin-ani-sync.dll
```
