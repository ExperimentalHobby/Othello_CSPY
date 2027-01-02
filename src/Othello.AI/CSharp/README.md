# Othello.AI/CSharp — C# フォールバック AI

Python が利用できない環境でのフォールバック AI です。`PythonSubprocessAI` が Python プロセスの起動に失敗した場合、`GameViewModel` は自動的にこの実装へ切り替えます。

> アルゴリズム・評価関数の考え方は [Python/README.md](../Python/README.md) の「5. アルゴリズム詳細」「6. 評価関数」を参照してください。ただし C# 版は簡易版のため、仕様の一致は保証しません（Issue #314）。  
> IPC プロトコル・ハンドシェイクの詳細は [Python/README.md](../Python/README.md) を参照してください。  
> Rust 拡張のビルド手順は [Rust/README.md](../Rust/README.md) を参照してください。

---

## ファイル構成

| ファイル | 役割 |
|---------|------|
| `AlphaBetaAI.cs` | αβ探索エンジン本体。`IAIStrategy` を実装し、`GameViewModel` から呼ばれる |
| `Evaluator.cs` | 位置重みスコア・Mobility スコア・終局評価を計算する静的クラス |

---

## AlphaBetaAI

### 役割

αβ枝刈り（Alpha-Beta Pruning）+ Zobrist トランスポジションテーブルによる C# 純粋実装 AI。  
合法で妥当な手を返すための簡易版です。Python / Rust バックエンドと同じ評価値・着手になることは保証しません（Issue #314）。

### 難易度別の探索方式

| 難易度 | 探索方式 | `depth` | `time_ms` |
|--------|---------|---------|-----------|
| イージー | 固定深さ | 2 | — |
| ノーマル | 固定深さ | 5 | — |
| ハード | 反復深化 | 最大 10 | 8000 ms |

- **固定深さ**（`GetBestMoveFixedDepth`）: Easy / Normal で使用。指定深さまで一度だけ探索。
- **反復深化**（`GetBestMoveIterativeDeepening`）: Hard で使用。深さ 1 から順に探索し、時間制限（8 秒）に達したら直前の完了深さの結果を採用。

### Zobrist トランスポジションテーブル

同一局面を再探索するコストを削減するキャッシュ機構です。

- キー: `(Zobrist ハッシュ, IsMaximizing)`（Python / Rust と同じ）
- 値: `TTEntry { Score, Depth, NodeType, BestMove }`（`BestMove` は反復深化でのみ保存）

`NodeType` によって境界値の再利用方法を制御します。

| NodeType | 意味 | 再利用条件 |
|----------|------|----------|
| `Exact` | αβ窓内で得た正確値 | そのまま返す |
| `LowerBound` | βカット（fail-high）で得た下界値 | `alpha = max(alpha, score)` |
| `UpperBound` | αを改善できなかった（fail-low）上界値 | `beta = min(beta, score)` |

### ムーブオーダリング

```csharp
moves.OrderByDescending(m => Evaluator.GetPositionWeight(m.Row, m.Column))
```

コーナー・辺など位置重みの高い手を優先探索することで枝刈り効率を向上させます。

反復深化では、TT に保存した前の深さの最善手（窓内の最善手か枝刈りを起こした手）を先頭にします。固定深さ探索は位置重み順のままです。

---

## Evaluator

### 中盤評価（`Evaluate`）

空きマス数に応じてフェーズ（序盤/中盤/終盤）を切り替える。

```
序盤（空き > 44）: 位置重み + Mobility × 20
中盤（20 ≤空き ≤ 44）: 位置重み + Mobility × 10 + Stability × 25 + Frontier差 × 5
終盤（空き < 20）: 石数差 × 10 + 位置重み + Mobility × 10
```

**位置重みテーブル（`EvaluationWeights`）:**

```
[100, -20,  10,   5,   5,  10, -20, 100]
[-20, -50,  -2,  -2,  -2,  -2, -50, -20]
[ 10,  -2,   5,   1,   1,   5,  -2,  10]
[  5,  -2,   1,   2,   2,   1,  -2,   5]
[  5,  -2,   1,   2,   2,   1,  -2,   5]
[ 10,  -2,   5,   1,   1,   5,  -2,  10]
[-20, -50,  -2,  -2,  -2,  -2, -50, -20]
[100, -20,  10,   5,   5,  10, -20, 100]
```

| マス | 重み | 理由 |
|------|------|------|
| コーナー | +100 | 取り返せない最重要マス |
| X-square（コーナー斜め隣） | −50 | コーナーを相手に献上するリスク |
| C-square（コーナー辺隣） | −20 | 同様のリスク |
| 辺 | +10 | 比較的安定 |

**Mobility（着手可能数）:**

```
AI の有効手数 − 相手の有効手数
```

**Stability（安定石、中盤のみ）:**

`CountStable` が絶対にひっくり返せない石（コーナー起点の flood-fill で4軸すべて安定と判定された石）の数を返す。`(自分の安定石数 − 相手の安定石数) × 25`。

**Frontier（フロンティア、中盤のみ）:**

`CountFrontier` が空きマスに隣接する石（不安定性の代理指標）の数を返す。少ないほど守りやすい盤面とみなし、`(相手のフロンティア数 − 自分のフロンティア数) × 5`。

### 終局評価（`EvaluateFinal`）

| 結果 | 返す値 |
|------|--------|
| 勝利 | `+10000 + 石差×100 + depth`（石差を広げる。同じ石差なら早い勝ち） |
| 引き分け | `0` |
| 敗北 | `−10000 + 石差×100 − depth`（石差を縮める。同じ石差なら遅い負け） |

石差は盤上の石の数の差（空きマスは数えない）で、負けでは負の値です。

中盤評価値（最大でも数百程度）と桁を大きく離すことで、終局の勝敗を常に優先します。

---

## テスト

C# AI のテストは `src/Othello.Tests/AI/Core/AlphaBetaAITests.cs` にあります。

```bash
dotnet test src/Othello.Tests/Othello.Tests.csproj
```

主なテストケース:

| テストクラス | 内容 |
|------------|------|
| `GetBestMoveTests` | 初期盤面での合法手返却、連続呼び出しで常に合法手 |
| `GetBestMoveIterativeDeepeningTests` | Hard モードで時間制限内に合法手を返す |
| `EvaluatorTests` | フェーズ切替（序盤/中盤/終盤）・Stability・Frontier・終局評価の正確性 |
