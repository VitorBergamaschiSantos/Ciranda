# Retorno dos testes manuais

Itens relatados durante os testes à mão. Cada um fica aberto até ser corrigido e verificado.

| # | Data | Relato | Causa | Status |
|---|---|---|---|---|
| 1 | 2026-11-28 | Ctrl sobre um PDF → COMPRIMIR → diálogo "Algo deu errado" com `InvalidOperationException: No handler for slice Tool/compress`. | As ferramentas com janela (Marco 6) ainda não existem, e o `SliceExecutor` lança uma exceção crua. | Aberto (Marcos 5/6) |
| 2 | 2026-11-28 | Mesmo caso: o diálogo mostra o texto técnico da exceção em vez de uma mensagem humana. | `SliceExecutor` lança `InvalidOperationException` sem `CirandaException`. Até as ferramentas ficarem prontas, a fatia deve vir desabilitada com o motivo, em vez de falhar ao soltar. | Aberto |
| 3 | 2026-11-28 | Convert sobre PDF → DOCX e DOCX → ODT: tarefas falharam em silêncio (só no log). | Conversores de documentos ainda não existiam (Marco 5) e o HUD ainda não existia (Marco 3). | Marco 3: o HUD mostra a falha e o `SliceSupport` desabilita, com o motivo, as fatias sem implementação. Conversores no Marco 5. |
