# Progresso dos marcos

Atualizado a cada etapa. Usado para retomar o trabalho exatamente de onde parou.

| # | Marco | Status | Commit |
|---|---|---|---|
| 1 | Base | ✅ concluído | 32d1e38 |
| 2 | Interação + DragHarness | ✅ concluído (7/7 cenários) | 1f9a135 |
| 3 | Roda final (neumórfico + vidro), molas, HUD, fps | ✅ concluído | (ver git log) |
| 4 | Imagens/áudio/vídeo/legendas/compactados + matriz | ✅ concluído | (ver git log) |
| 5 | PDF/Documentos/Apresentações/Planilhas/EPUB + matriz | ✅ concluído (página "Mecanismos" vai com as Configurações no Marco 8) | (ver git log) |
| 6 | Ferramentas com janela | 🔄 em andamento | |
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
Marco 6: janelas WPF-UI das ferramentas (prévia ao vivo, Salvar/Cancelar, Enter/Esc, última escolha lembrada)
e os executores de cada ferramenta com testes (caso feliz + borda). Ordem: Comprimir (imagem/vídeo/áudio/PDF),
Metadados, Aparar, Recortar, Velocidade, Quadro, Dividir vídeo, Normalizar, Visualizar, Bipe, Editar, Anotar,
Fundo, Ocultar (imagem/vídeo), Organizar PDF, Mesclar PDFs, Colagem, Juntar vídeos.
