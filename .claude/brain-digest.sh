#!/bin/sh
# Injetado no contexto no inicio de cada sessao pelo hook SessionStart.
#
# Nao despeja o vault inteiro: um despejo grande so afoga o resto do contexto. O que entra sao as
# duas regras que governam tudo, as armadilhas pelo nome, as decisoes pelo nome, e a contagem por
# pasta — o suficiente para saber QUE existe nota sobre a area que vai ser tocada, e qual abrir.
# Abrir continua sendo trabalho.
VAULT="$(dirname "$0")/../SISYPHOS-Vault"

[ -d "$VAULT" ] || exit 0

echo "=== CEREBRO DO PROJETO (SISYPHOS-Vault) ==="
echo "Regra: consultar antes de mexer, atualizar na mesma entrega."
echo "Abra a nota inteira antes de tocar a area dela; aqui vai so o mapa."
echo

echo "--- As duas regras que governam tudo ---"
echo "  1. Nenhum dos dois decide que funcionou. A medicao e da maquina."
echo "  2. Quem vigia e a ferramenta; quem julga e o supervisor."
echo

echo "--- Armadilhas (abrir a que couber ANTES de mexer) ---"
ls "$VAULT/armadilhas" 2>/dev/null | sed 's/\.md$//' | sed 's/^/  - /'
echo

echo "--- Decisoes (a alternativa recusada esta escrita) ---"
ls "$VAULT/decisoes" 2>/dev/null | sed 's/\.md$//' | sed 's/^/  - /'
echo

echo "--- Perguntas abertas com metodo, sem numero ---"
ls "$VAULT/medicoes" 2>/dev/null | sed 's/\.md$//' | sed 's/^/  - /'
echo

echo "--- Notas por pasta ---"
for d in regras decisoes armadilhas medicoes sessoes; do
    n=$(ls "$VAULT/$d" 2>/dev/null | wc -l)
    printf '  %-12s %s notas\n' "$d" "$n"
done
echo

echo "Indice: SISYPHOS-Vault/00 INDEX.md   Desenho: PRD.md   Regras: CLAUDE.md"
echo "Commits: ingles, primeira pessoa, um por atualizacao, SEM trailer de ferramenta."
