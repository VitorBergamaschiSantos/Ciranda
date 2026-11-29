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
| 7 | Ações de arquivo + prateleira | ✅ concluído (559 testes, DragHarness 12/12) | (ver git log) |
| 8 | Bandeja, Configurações, 1ª execução, pt-BR/en, notificações | ✅ concluído (563 testes, DragHarness 15/15) | (ver git log) |
| 9 | Empacotamento (self-contained, instalador, README) | ✅ concluído (instaladores x64 e arm64; x64 instalado, testado 15/15 e desinstalado limpo) | (ver git log) |
| — | Correções pós-entrega (2026-11-29) | ✅ fundo retangular atrás da roda corrigido; estilo **Vidro líquido**; cores por formato; legenda em cápsula (572 testes, DragHarness 16/16, instalador 1.0.1) | (ver git log) |

## Pedidos do usuário além da especificação
- 2026-11-28: além do estilo neumórfico, um estilo de roda **"vidro"** (Frutiger Aero / iOS recente:
  translúcido, brilho especular, desfoque) selecionável nas Configurações. Sem marcas da Apple.
- Itens de `docs/feedback-testes.md` (fatias não implementadas devem vir desabilitadas com motivo).
- 2026-11-29 (usuário usando o app instalado):
  1. a roda aparecia dentro de um retângulo escuro em vez de só a roda → corrigido (D42);
  2. mais um estilo, **vidro transparente de verdade** que deixa ver o que está atrás, imitando o
     "liquid glass" do iOS → estilo "Vidro líquido" (D43); o "Vidro" antigo passou a se chamar "Vidro fosco";
  3. cores próprias por formato de destino (DOCX azul, PPTX laranja, XLSX verde…) → D44.

## Regras de autonomia (usuário ausente)
- Não fazer perguntas; decidir pelo padrão sensato e registrar em `docs/decisions.md`.
- DragHarness pode rodar: avisar numa linha e esperar 5 s antes.
- Encerrar instâncias de `Ciranda.exe` antes de compilar (o executável fica travado).

## Próximo passo
Todos os marcos concluídos. Pendências que dependem do usuário ou de hardware: testes manuais de
`docs/QA-manual.md` (Compartilhar, encaixe da prateleira, tutorial, menu de contexto no Windows 11), instalador
arm64 em hardware ARM, rotas LibreOffice numa máquina com LibreOffice, assinatura do instalador.
