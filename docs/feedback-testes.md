# Retorno dos testes manuais

Itens relatados durante os testes à mão. Cada um fica aberto até ser corrigido e verificado.

| # | Data | Relato | Causa | Status |
|---|---|---|---|---|
| 1 | 2026-11-28 | Ctrl sobre um PDF → COMPRIMIR → diálogo "Algo deu errado" com `InvalidOperationException: No handler for slice Tool/compress`. | As ferramentas com janela (Marco 6) ainda não existem, e o `SliceExecutor` lança uma exceção crua. | Corrigido no Marco 6: COMPRIMIR abre a janela da ferramenta (Alta/Equilibrada/Pequena) e o teste `Editor_loads_and_its_options_run(pdf-compress)` executa a tarefa. |
| 2 | 2026-11-28 | Mesmo caso: o diálogo mostra o texto técnico da exceção em vez de uma mensagem humana. | `SliceExecutor` lança `InvalidOperationException` sem `CirandaException`. Até as ferramentas ficarem prontas, a fatia deve vir desabilitada com o motivo, em vez de falhar ao soltar. | Corrigido: fatias sem implementação vêm desabilitadas com o motivo (Marco 3) e o `SliceExecutor` agora captura qualquer falha e mostra uma mensagem humana (detalhes técnicos só em "Copiar detalhes"). |
| 3 | 2026-11-28 | Convert sobre PDF → DOCX e DOCX → ODT: tarefas falharam em silêncio (só no log). | Conversores de documentos ainda não existiam (Marco 5) e o HUD ainda não existia (Marco 3). | Marco 3: o HUD mostra a falha e o `SliceSupport` desabilita, com o motivo, as fatias sem implementação. Conversores no Marco 5. |
