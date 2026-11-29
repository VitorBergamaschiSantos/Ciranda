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
| 8 | Bandeja, Configurações, 1ª execução, pt-BR/en, notificações | 🔄 em andamento | |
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
Marco 8: menu da bandeja completo (Abrir arquivo…, Pausar atalhos, Prateleira, Configurações, Sair);
Configurações (NavigationView: Geral, Atalhos, Aparência com estilo da roda, Saída, Qualidade, Mecanismos,
Formatos, Sobre/licenças) — rascunho em `src/Ciranda.App/Settings/`; tutorial da 1ª execução; atalho global
Ctrl+Alt+Espaço com a seleção do Explorer/área de trabalho e roda em modo foco (setas/Enter/Esc/Tab);
"Abrir na Ciranda" no menu de contexto (`--open`, agregando várias chamadas); `--settings`; reinício para
trocar o idioma. Registro (Run/menu) só ao ligar a opção ou pelo instalador.
