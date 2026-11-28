# Progresso dos marcos

Atualizado a cada etapa. Usado para retomar o trabalho exatamente de onde parou.

| # | Marco | Status | Commit |
|---|---|---|---|
| 1 | Base | ✅ concluído | 32d1e38 |
| 2 | Interação + DragHarness | ✅ concluído (7/7 cenários) | 1f9a135 |
| 3 | Roda final (neumórfico + vidro), molas, HUD, fps | ✅ concluído | (ver git log) |
| 4 | Imagens/áudio/vídeo/legendas/compactados + matriz | 🔄 em andamento | |
| 5 | PDF/Documentos/Apresentações/Planilhas/EPUB + matriz | ⏳ | |
| 6 | Ferramentas com janela | ⏳ | |
| 7 | Ações de arquivo + prateleira | ⏳ | |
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
Marco 4: ProcessRunner + Job Object, Ciranda.Fixtures, conversores de imagem (PDF), áudio, vídeo, legendas e
compactados, ferramentas diretas (Mudo, Extrair, Canais), matriz de conversão gerada do catálogo.
