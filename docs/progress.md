# Progresso dos marcos

Atualizado a cada etapa. Usado para retomar o trabalho exatamente de onde parou.

| # | Marco | Status | Commit |
|---|---|---|---|
| 1 | Base | ✅ concluído | 32d1e38 |
| 2 | Interação + DragHarness | ✅ concluído (7/7 cenários) | 1f9a135 |
| 3 | Roda final (neumórfico + vidro), molas, HUD, fps | ✅ concluído | (ver git log) |
| 4 | Imagens/áudio/vídeo/legendas/compactados + matriz | ✅ concluído | (ver git log) |
| 5 | PDF/Documentos/Apresentações/Planilhas/EPUB + matriz | ✅ concluído (página "Mecanismos" vai com as Configurações no Marco 8) | (ver git log) |
| 6 | Ferramentas com janela | ✅ concluído (29 janelas, 543 testes, DragHarness 10/10) | (ver git log) |
| 7 | Ações de arquivo + prateleira | 🔄 em andamento | |
| 8 | Bandeja, Configurações, 1ª execução, pt-BR/en, notificações | ⏳ | |
| 9 | Empacotamento (self-contained, instalador, README) | ⏳ | |

## Pedidos do usuário além da especificação
- 2026-11-28: além do estilo neumórfico, um estilo de roda **"vidro"** (Frutiger Aero / iOS recente:
  translúcido, brilho especular, desfoque) selecionável nas Configurações. Sem marcas da Apple.
- Itens de `docs/feedback-testes.md` (fatias não implementadas devem vir desabilitadas com motivo).

## Regras de autonomia (usuário ausente)
- Não fazer perguntas; decidir pelo padrão sensato e registrar em `docs/decisions.md`.
- DragHarness pode rodar: avisar numa linha e esperar 5 s antes.
- Encerrar instâncias de `Ciranda.exe` antes de compilar (o executável fica travado).

## Próximo passo
Marco 7: ações de arquivo (Alt): Compartilhar (DataTransferManagerInterop), Flutuar (prateleira com arrastar
para fora/para dentro e encaixe na borda), Copiar (FileDrop + Preferred DropEffect), Mover (pastas recentes,
conflitos "nome (2)", cópia+exclusão entre volumes), Copiar caminho, Terminal (wt -d → PowerShell). Rascunhos
em `src/Ciranda.App/Actions`, `src/Ciranda.Engines/Actions/FileMover.cs`, `src/Ciranda.Interop/Shell`.
Cenários novos no DragHarness: Ctrl→COMPRIMIR num PDF abre a janela e Enter salva; Alt→FLUTUAR.
