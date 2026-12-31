# AI 仕様書（Python 層）

> **この README は Python 層（`ai.py` / `alpha_beta_py.py` など）の詳細仕様書です。**  
> AI 層全体の概要・フォールバック構成・IPC プロトコル概要は [../README.md](../README.md) を参照してください。  
> C# フォールバック AI の詳細は [../CSharp/README.md](../CSharp/README.md) を参照してください。  
> Rust 拡張のビルド手順は [../Rust/README.md](../Rust/README.md) を参照してください。

---

## 1. 概要

本プロジェクトの AI はオセロ専用の思考エンジンです。探索の本体は **Rust（PyO3 拡張）** で実装し、Python がその窓口となって C# と連携します。  
C# (.NET 10 / WPF・WinUI3・コンソール) のゲーム本体とは別プロセスで動作し、**stdin / stdout を通じた JSON 通信**でやり取りを行います。

呼び出しの流れは **C# → Python → Rust** です。Python（`ai.py`）が C# からのリクエストを受け取り、探索処理を Rust 拡張（`othello_ai_rust`）へ委譲します。Rust 拡張が利用できない環境では、**純 Python 実装に自動でフォールバック**します（着手選択は同一で、変わるのは速度のみ）。

- **探索エンジン**: Rust（PyO3 / abi3 拡張モジュール）。フォールバックとして純 Python 実装を同梱
- **IPC 窓口**: Python 3.8 以上（`ai.py`）
- **アルゴリズム**: アルファベータ探索（Alpha-Beta Pruning）+ ムーブオーダリング
- **動作方式**: C# から起動されるサブプロセス（Python）として実行し、Python が Rust をインプロセスで呼び出す

---

## 2. モジュール構成

```
src/Othello.AI/Python/             Python 層（C# との窓口 + フォールバック）
├── ai.py             メインループ（起動時ハンドシェイク + C# との IPC 制御）
├── alpha_beta.py     バックエンド選択シム（Rust 優先 / Python フォールバック）
├── alpha_beta_py.py  純 Python アルファベータ探索（フォールバック実装）
├── evaluator.py      盤面評価関数（フォールバックが使用）
└── board.py          盤面操作ユーティリティ（フォールバックが使用）

src/Othello.AI/Rust/               Rust 層（探索本体・PyO3 拡張）
├── src/lib.rs        探索・評価・盤面操作（Python 版と挙動一致）
├── Cargo.toml
├── pyproject.toml    maturin ビルド設定
└── build_rust.ps1    ビルド & 拡張モジュール配置ヘルパー
```

| モジュール | 役割 |
|-----------|------|
| `ai.py` | stdin から JSON リクエストを受け取り、AI を呼び出して stdout へ結果を返すループ処理 |
| `alpha_beta.py` | バックエンド選択シム。`othello_ai_rust`（Rust）が import できれば委譲し、できなければ `alpha_beta_py` を使う。`BACKEND` 変数で現在の実装を判別できる |
| `alpha_beta_py.py` | 純 Python のアルファベータ探索エンジン（Rust 拡張が無い環境向けのフォールバック） |
| `evaluator.py` | 中盤評価（フェーズ切替 + 位置重み + Mobility + Stability + Frontier）と終局評価（石数差）を提供（フォールバックが使用） |
| `board.py` | 盤面の表現・有効手列挙・着手・反転計算などの純粋関数群（フォールバックが使用） |
| `Othello.Rust`（`lib.rs`） | 探索・評価・盤面操作の Rust 実装。PyO3 で `get_best_move(board, player, depth)` を Python へ公開する。内部盤面はフラットな `[i8; 64]` で高速に扱う |

![AI モジュール ブロック構成](https://www.plantuml.com/plantuml/svg/XLHDJnD16BxlhtYZbnAnrNZpO43aW4OWuisQPhOTwCRjxcPtIj8OatOtI96WDGgAYf5QGL04n0-C0Zzcs2tz5yx7RbbgrHwQsPbvFkPztfa-Xo2R50kwGZIYO-WV0khLgRjBlNVK-qMz3-nxWNeRrFEekncipWRLcg9OA7i7JM0uDN0Q4idXmPjm_bpFARYh0FjbpO9b6jWWS6kqHFAcCLPKBTlCOiVf7xeDo861CQGfzs8qSX_ususquTZPr0Z9Orqtat8-rOKPQKchb3QejqpT1lLsc5FXzncaO6Xq0FpgDtz_MQWnhJ_GkfL76HKJ5BBKvFce-rvmpRGgky63rzJzJhqtaaIL96tBpIzF8RHDlNdghibojQaYptzLpbWbAUxM1OvnB5DlaTEu1y73UlDBFLIsIjsOy2JIYuYOjc1flcoqbkf7Q_E7-ykjXNemloN0UB8RL3MHdOl1WYTpXtklgBSYpd2Vkc-fjou7WaND2PPx9pAxKNJ8dudnsHH0WbOMQUK7hQo0hgb9s-dU7ICNW1SiJ71Q2EzGTojjJ632gkIGJC6Sn8aULgPoBUgIgO-jXLde7nsYvSV2dwrgHgwJNPOmJ9Gtz4xQY36oFZdE8XJuHnJK-ybQGTHdWRhhOb0MLU9-sqOSZEniljDAF9Qq4GOdFKGVcN7DG7heut1lhhdtgJKzHoi7S0QkcwgcQwJ4jZU_klvsMVArHJb7fsGyM5bDjadBYSCxGhc0xk1sTREchkCioOphcYMNyyZ98ACaPjW4hQpJobfORTu-l1VuFUQwPyzU0f13W8lWa9ncfDY_MIHmTMnaE6qadFORqAD4EoLCZM0d8nSYlM3fg8JjNiXXY-GPL8r1HUnTeBA8hV8BVvV5_fYwFrYfsj1aKgXQ9VWhLBHsy8g5-qJqmqomw7AAI52gowmPXR_wz6ZZin9Do5KUYX0uZliu-YZj3emuSsJgH5vf8nPN68OIQNI04_7iUSdaKSKkF1bL-v-sJc3KN3oX_zkAD3h07ROKmoGOR6qYJy0Sv-yhWCRQrsQLhzRysWgjh1vDh_kpytvrEdXvm9OlzmzS6no-0dvZXbqajkvN6txrdVzeyyZRKp2BXdDsCaUF0tllSgolaux9Z6x2o1Y_qlp2iqk-SRY_v6yyPxjOwgqfVlluOTmPwQ3h0tyisCT6nOB-6m)

<details>
<summary>PlantUML ソース</summary>

```plantuml
@startuml
title AI モジュール ブロック構成

package "C# (.NET 10)" {
    component [PythonSubprocessAI] as CSai
}

package "Python 層\nsrc/Othello.Python/" {
    component [ai.py\nメインループ / IPC 制御] as ai

    component [alpha_beta.py\nバックエンド選択シム] as ab

    package "純 Python フォールバック" {
        component [alpha_beta_py.py\nアルファベータ探索] as abpy
        component [evaluator.py\n盤面評価関数] as ev
        component [board.py\n盤面操作ユーティリティ] as bd
    }
}

package "Rust 層\nsrc/Othello.Rust/  (すべて lib.rs)" {
    component [PyO3 バインディング\nget_best_move()\n【Python 公開 API】] as rbind
    component [探索エンジン\nbest_move() / alpha_beta()\n【アルファベータ探索・ムーブオーダリング】] as rsearch
    component [評価関数\nevaluate() / evaluate_final()\n【位置重み + Mobility / 終局評価】] as reval
    component [盤面操作\nget_valid_moves() / make_move()\ncollect_flips() / has_any_flip() など] as rboard
}

CSai    -->  ai      : stdin/stdout JSON\n(subprocess)
ai      -->  ab      : get_best_move(board, player, depth)
ab      -->  rbind   : get_best_move()\n【通常パス】
ab      ..>  abpy    : get_best_move()\n【Rust 未ビルド時】
rbind   -->  rsearch : 委譲
rsearch -->  reval   : evaluate()\nevaluate_final()
rsearch -->  rboard  : get_valid_moves()\nmake_move() など
reval   -->  rboard  : (盤面操作)
abpy    -->  ev      : evaluate()\nevaluate_final()
abpy    -->  bd      : get_valid_moves()\nmake_move() など
ev      -->  bd      : (盤面操作)

note right of ab
  import 成否で自動切替
  BACKEND 変数で判別可能
end note

note right of rbind
  .pyd / .so は OS・アーキ依存
  未配置なら自動フォールバック
end note
@enduml
```

</details>

---

## 3. C# との通信仕様（IPC プロトコル）

### 通信方式

- **方向**: C# プロセス ↔ Python サブプロセス
- **媒体**: 標準入出力（stdin / stdout）
- **形式**: 改行区切りの JSON（1リクエスト = 1行）
- **エンコーディング**: UTF-8（BOM なし）

### プロセスのライフサイクル

```
StartNewGame()
  └─ py -u ai.py を起動（1ゲームにつき1プロセス）
       ↓  起動直後: stdout に {"backend": "rust" | "python"} を出力（ハンドシェイク）
       ↑  C# がハンドシェイクを読んで EngineName（AI: Rust / AI: Python）を確定
       ↕  1 手ごとに JSON のやり取りを繰り返す
EndGame() / 新規ゲーム開始
  └─ stdin を閉じて Python プロセスを終了
```

> Python プロセス内では、`ai.py` が受け取ったリクエストを Rust 拡張（`othello_ai_rust.get_best_move`）へ委譲します（未ビルド時は純 Python 実装）。**C# から見た通信仕様は AI の実装言語に依らず不変**で、C# 側（`PythonSubprocessAI`）に変更はありません。以下のシーケンス図などは最善手を返す場合の流れです。定石やランダム選択を含む着手の選び方は「7. 難易度設定」を参照してください。

![AI サブプロセス通信シーケンス](https://www.plantuml.com/plantuml/svg/dLHVRz9G57_lfxYfBv00EeqlF9WLeWOVvaAVp5Z8XTv8az8sxMMJc2NGcon3C3EweJ76o8jkBijqIeQAySDSof-dVGLFMncKlIpsgJazlp_dd1yisnHRj5BM1AfIZI0fWxZJvQpDsMlEZhdpYpi_9hMtWpyTxfnnrkVELyw-GL4GJ42gHTN4EaLY-bfEZwnMQSdGvKh1j8mYiMqf4nKHjb5Q3ZS7VG30QiAi1ZshZy8zM3DBE5yW54CBj7BsWZF6dHFk77WEM6DIxmsVlG_GKYgCpbPiYeRDZjll0jQW9Q9fHXwhUGi-193iWgdHzpqqCtQXdfyPl2S8QHd5xy0hIYBPszmAsRoFooGIpUcyrZAhA5v1_b2yzfmxByVTCxUvB-0YLJSm9TwGWcOO9Ypvr5ic-p2fdOuxhK7lM43mpD7RL55rj0GVqGFvuKfEVoeM36mfOd9jBP58hA_7H5F3LMA9oQMOg12JbiJaxIsV9gJd5O0HUAKKy3uc5EQoQRviR928Jnb30LCC-JJHC0UiDYXe5CsjbTTRxixXQE_0tJqPiz_d_Hs8YTlhdVSRVhltW238PcMGNJX1ugesGbRWPDCQaCQd8qKiOpE6YeOsWoXa4KGqc_pp_-upPwyuEu8CWMtEzhbpw5_Zw29abwU0yuEKvEKY1R6GClytWfUYQT6ZlE8GKnZHbU0QdgbfL1QWSx3fxRpxGtTQ3e9bL6WuMK0W9c_6HE0GaxUsX4lgWYyy5y-xkX847rr7m_QNySVTMQJRJVTJCwS72OPVmQJTuFKtt6aAypxc_s56NMVmSnkEGPwe5DtmjX-MNmRzIbdx2m)

<details>
<summary>PlantUML ソース</summary>

```plantuml
@startuml
title AI サブプロセス通信シーケンス

participant "C#\n(PythonSubprocessAI)" as CS
participant "Python\n(ai.py)" as PY
participant "alpha_beta.py\n(バックエンド選択)" as AB
participant "Rust 拡張\n(othello_ai_rust)" as RS
participant "純 Python\n(alpha_beta_py)" as PYF

CS -> PY : StartNewGame()\n「py -u ai.py」を起動
activate PY

loop ゲーム進行中
    CS -> PY : stdin 1行 JSON\n{"board":[[...]],"player":1,"depth":5}
    activate PY

    PY -> AB : get_best_move(board, player, depth)
    activate AB

    alt Rust 拡張が利用可能（通常）
        AB -> RS : othello_ai_rust.get_best_move(board, player, depth)
        activate RS
        RS --> AB : (row, col)
        deactivate RS
    else Rust 未ビルド（フォールバック）
        AB -> PYF : AlphaBetaAI.get_best_move(board, player, depth)
        activate PYF
        PYF --> AB : (row, col)
        deactivate PYF
    end

    AB --> PY : (row, col)
    deactivate AB

    PY --> CS : stdout 1行 JSON\n{"row":2,"col":3}
    deactivate PY
end

CS -> PY : EndGame() / 新規ゲーム開始\nstdin を閉じる
PY --> CS : プロセス終了（exit 0）
deactivate PY
@enduml
```

</details>

### 3-1. 通常時（Rust 拡張あり）の処理フロー

`alpha_beta.py` が `othello_ai_rust` の import に成功（`BACKEND = "rust"`）した場合のフローです。探索・評価・盤面操作はすべて Rust 内部で完結するため、`board.py` / `evaluator.py` は呼び出されません。

![AI 処理フロー ― 通常時（Rust 拡張あり）](https://www.plantuml.com/plantuml/svg/ZPHDRnfN58RtyokE9XkG2RKNtU1QYPj6LLhLZUgbiT0uZCkemmnYXbWeYZGV2OO0QOs2AQcj11hLgHkxYLqhsC7Aelly21zVFbR-2ptt0ZPEfQgpG3ENUvxptlUSUwvRjfAsCqbTiZLRLs7s5h3Ltxe_vT2leh-3VXjEd2hqdQUirUhKlRDs_hkCPKEds63j0tGzz1wTjGkI93YI5Bbn1T0jeLDAPU5g1XGjdCgYKqQlqZjuouhLgB5mEsidJ6C-ivHActTKovgz5PxdqNFgofTAKWq45wS9fEYfX19RKcs529m9ffrGTTsCALeipJKG4xHaoapRKUCaLu7FPszyVNFk2vW1cVyl4sKbeT6X0kZjqKdGVzvtzdgDqcbhvreGD0i2MTKAIX80byqHbXtNZ0XyDV_j7A2_ZTwVwBr4xn3zVDznJzyteiOzUSbKqd4vih0G3eSN5qDoIbUoQbgEJ8Nak9go4tBaq_lJWYfEFy9v5VPZZH3elqD_ZUln3gF6zwfDXxJiMDAygmO4EWG3OWW4BYX2rzhexhFL8tJhG_QuFv6eyP4xuVy5TbjiwqblPqyWKrG3pTPC0-IFhRvSTfPxsFTVKjbbk4Tn9AQpKM2F3Zk58ilNEgLwr3WzBdUFT_khPNJVevyJxg-Z_mUwM_rwkVyyXzwnMCmJcWeptE1jYnU7U-_le_UQaWXj0CDITZQsEu-RtR-QwEuofzxxTOEoyexZhLX4nqMNFb_0XpVm6NpO6wypY2UIL7vG1wPm0xQwlxpeRpRHsqV_2IK_Q-UwcmunfqVxkP5t5LsBYo1h4DLvrI01vyVc5H8d7qLfon3e7dZiZNFMVaPsj1ezvo6wr4lUHP2xZMuj2EIrSKaY9LKfOqQnrTYoPYXw81WrM76JvN-7gKbw9hhFzjdRtRzhz3KXQWcVGATQOwKQdEGh_zf3QwDTh5r5jypoENJNO78aLzKjbKlkhHNGVongK1321s4pCp3vtpgvmairfpj3bdfDc81lp2LDrsownAF5yRGGOBaoQxqUWrwqTa0q_w1ThqvnumURnwv3xHncnBLbQVWsx1R334gZ3dNO-WDo7G9fSoK4TqnTiBlD8xRxb3FkNrpPqImmC_RvC7Wbni2cQCl3Ys50C3d2YJ8HvGZzyBi_he1Clsd4-MGBdi_7mQ3X-Vlh1NH_Xi5Cf3GrFdMzTyAg2dNGwL5kcazNCoLT9secgVy3)

<details>
<summary>PlantUML ソース（アクティビティー図）</summary>

```plantuml
@startuml
title AI 処理フロー ― 通常時（Rust 拡張あり）

start

:C# が「py -u ai.py」を起動\n[PythonSubprocessAI.StartNewGame()];

:alpha_beta.py が othello_ai_rust を import\n→ BACKEND = "rust";

while (ゲーム進行中?) is (yes)

  :C# → stdin: JSON リクエスト送信\n{"board":[[...]],"player":1,"depth":5};

  :ai.py: JSON を受信・パース\nget_best_move(board, player, depth) を呼び出す;

  :alpha_beta.py:\nothello_ai_rust.get_best_move(board, player, depth) へ委譲;

  partition "othello_ai_rust （Rust 拡張内部）" {
    :有効手列挙\n位置重みテーブルで降順ソート（ムーブオーダリング）;

    while (未探索の候補手がある、かつ α < β?) is (yes)
      :make_move() で盤面コピー＆着手;
      :get_valid_moves() で次の有効手を列挙;
      if (終局？\n両者とも有効手なし) then (yes)
        :evaluate_final()\n勝利 10000+石差×100+depth / 敗北 −10000+石差×100−depth / 引き分け 0;
      elseif (葉ノード？\ndepth == 0) then (yes)
        :evaluate()\n位置重みスコア + Mobility スコア;
      else (再帰)
        :alpha_beta() を depth-1 で再帰呼び出し;
      endif
    endwhile (no)

    :最善手 (row, col) を確定;
  }

  :ai.py → stdout: JSON レスポンス送信\n{"row":row,"col":col};

endwhile (no / EndGame)

:C# が stdin を閉じ Python プロセスを終了;

stop
@enduml
```

</details>

---

### 3-2. Python フォールバック時（Rust 未ビルド）の処理フロー

Rust 拡張（`othello_ai_rust.pyd` / `.so`）が配置されていない場合のフローです。`alpha_beta.py` が import の失敗を検知して `alpha_beta_py.AlphaBetaAI` へ切り替えます（`BACKEND = "python"`）。**C# から見た通信仕様は変わりません。**

![AI 処理フロー ― Python フォールバック時（Rust 未ビルド）](https://www.plantuml.com/plantuml/svg/dLNDJnj75B_xhnXjBslXk73ePLtKa1Ibj2gjIgKUCBAMU8bNNU-kx7Me5KNQdMsC7N029k3IWWWkIlbq4cWK82OSSiyVmNZySU9Vw9ln-WEI7beVh9sPDx_tU-_ztflhIKjEMAcuvhDKIrFGq0YYCy_gyndYBX5tdxWLT6uleU_JLipG4Tl4sx19t5tYpXFN9VXvRGLVLB8_f98Mggtk47UH7-OkAZcVZwFxVDBDJn1nveWzPwRHjHIIrQ2P9dQUu4BZrMiwknJMnriknbAJPiAuhIIJGoF1CNPxL9c-9SSLqJyH0Y1PCsDoP5AnP41WcCYmOegc6H5PZIGO1-AKaHetZGHy0lpsC-AS4JmBbzKf97edjUmyVRZ-XH_1PHs9ke4-lKJUxqD8kZ5qyvlXqI_H819CJau0yDt6rZuj_nxoALfIGM9QIJ9RtR0Kb53ln2m9R1Q1GoT_n7aUrZ_83YID6JbdJMUx_cGB89AMOVeKFQfE-NpJCHLg8H9ym7Fzj6aVD3RcgaVxm5XDUbuPHSZhUQO0TwEgBg6lnxuRXHhjG548tYBucBZPfkrKppR2-ZrXqf0JKK4Q7my6WnCJ0S7KvBII4AI1W11LJ2icI9_T3t5KNfus72xGnqM08EuRuYumFlWuhDzHBAX2qeh4ZRkAoA43g8KOG1pEpwykGFo7TEQ4E2iUTcy1fR0-nDOtO0dr_h-W9iX4jLGGgD25ZvXf9X6nnu5VGFUOFT3Wu3nAvlIkhAbHxZLvsQq_hBFyrbPpzE5nBJVBaylIIXylqxV5a8S69UA5MYPuXt_OpD0z9FX5MA-UvkkdvUPCdWdHpNY6xYuIVneUkVNLZsCGbFDNSoNVV9eX-9IVPpraJmYWdDgZKltl4cY6sYkDFrSP5sWe1uEqYUqG1vQRwFrBz3bwVt159LS2Zii_AvSod32c0-YseLq9khvcWnVw5hoKwtziDjTAqEO47nBt2N24zWvz1FnVigahlrYHoodT0qKLYRj7y2PnDtcZb3jvxa2pdgs_mlIbVL5PXrmURJJi1yG1SUDkKPmTuXJRlUnrfCTC0J8fsJ8Id9stKY9JgYvh7rTOYnwTNQFPRJJG3x---leXVLr-LuHL7pTYqsAfIEUAw3nR-C06zjfMjB94d3pDPeYpWFf37YysEbXWZOKSSH_nWkTuUArhWuEe_xz4SqMoeOvzTofrjX3grafiLRMscA-UhlfxJ5W2BgaM90zrnoNKXxur9bLDjM3sjZSx5s5uSPSzKIAHPlBqw4LF3DqE5Natjz9-RO0rGSkufx-BdPIr1gFtwRK57zlqmLQt9N2XrIUreopmzjGlrLPjklmhd2EnhNNkkbuwuQCShEvt1rzxeXefgpDIztZNh_6MFkwEL40J90Of0AGWmH-Re5S83kjHze3vEyzWQrmp0itb775-wxwkHVPau3SyjGMGVVKa4sAFABmCrm4r5TV-0G00)

<details>
<summary>PlantUML ソース（アクティビティー図）</summary>

```plantuml
@startuml
title AI 処理フロー ― Python フォールバック時（Rust 未ビルド）

start

:C# が「py -u ai.py」を起動\n[PythonSubprocessAI.StartNewGame()];

:alpha_beta.py が othello_ai_rust の import を試みる;

if (import 成功?) then (no / 未ビルド)
  :BACKEND = "python" に設定;
else (yes)
  note right: このフローは\nRust 未ビルド時のみ適用
  stop
endif

while (ゲーム進行中?) is (yes)

  :C# → stdin: JSON リクエスト送信\n{"board":[[...]],"player":1,"depth":5};

  :ai.py: JSON を受信・パース\nget_best_move(board, player, depth) を呼び出す;

  :alpha_beta.py:\nAlphaBetaAI.get_best_move(board, player, depth) を呼び出す;

  partition "alpha_beta_py.py (AlphaBetaAI)" {

    :board.py: get_valid_moves(board, player)\n→ 有効手リスト取得;

    :ムーブオーダリング\n位置重みテーブル (WEIGHTS) で降順ソート;

    while (未探索の候補手がある、かつ α < β?) is (yes)

      :board.py: make_move(board, row, col, player)\n→ 着手後の盤面（コピー）;

      :board.py: get_valid_moves(board, next_player)\n→ 次プレイヤーの有効手;

      if (終局？\n両者とも有効手なし) then (yes)
        :evaluator.py: evaluate_final(board, player, depth)\n→ 勝利 10000+石差×100+depth / 敗北 −10000+石差×100−depth / 引き分け 0;
      elseif (葉ノード？\ndepth == 0) then (yes)
        :evaluator.py: evaluate(board, player);
        note right
          board.py: (盤面操作)
          → 位置重みスコア + Mobility スコア
        end note
      else (再帰)
        :alpha_beta() を depth-1 で再帰呼び出し;
      endif

    endwhile (no / 全候補手を探索済み)

    :最善手 (row, col) を確定;

  }

  :ai.py → stdout: JSON レスポンス送信\n{"row":row,"col":col};

endwhile (no / EndGame)

:C# が stdin を閉じ Python プロセスを終了;

stop
@enduml
```

</details>

モジュール間の呼び出し順をより詳しく示したシーケンス図は以下のとおりです。

![AI Python フォールバック時シーケンス](https://www.plantuml.com/plantuml/svg/dLPTRzfc5BxthtZbtIGAq6JJRf0o5HBKPTEogaoTfb8X9xZ5ch4jU4cBfafWjmnAw9PsaALBjeAYhKaRbhIBagv9Sx5_ieCDNFKlxFWr1Bj9esY-mRn-pdEUysbVp50XJRCfcQCIbKKIcY6Wxu9H1sCPZ2tGNuF-gfT_t3vgWBu7nW7eEs2ynCEt1wNBEPfK5G963VGD-vdn38mVmJ10_zDQqSa5SYMReSHQtGJZ4NjOVdjGvZWDNKhpaYOebF1J7yIK4OSfcftJqkgycCc4PaPv8cJ8LDGBTd1e84W1BUTWBd_ZnGYobXJYSo8L48BGOqcWFxMb6-LUOT-w_wjZ7Gg_ppgkvHo2a7qKnfE1gb3uNP_YWY1d1Qgc7OlkHgtzfj6hDwtQjcCIkUerc5E5TC81TtvPxwqrhKVLzk6g0mvFSznKbFW_mTX8a4Jj4isAjou9AN5aDAP0Vb7B4N-Mi2H0lWhwm-xkdbcfSS8ybHO4Ajf9uHGLRzG5COs2aKPAQMgQ4fKcHLbMuu8KJzlL-RVua9ZhErPjEQQ4GrEVHsQdoIJXDPPfda3XMVVfbjbwp76ogchO7IzOfP_qyY-wZSNs_XP7y7B9pT24f909V4W-Ytuv6rE-SwBbWzUk1GA1wzTzl2OBEJ7D1oTyV4BKQ98FVdo7qNZqsmV8YBnC_qsHObqoD9x2c4OOfOyuJ3x2Q4Qz75XQTe3MZ8EfSnKpy3yO1xeO6xA6f_lAi06a12FAU9aS2iJvXoAirR9v_vLLhe2nYQC4Hec1MC7IqiqaLkd608kfPWclWxx9RlAsaJs2szWyNqTcBdtwLPJqLggz9qNG3ncaDEgex5UioMOFXxG1nWgRuIFhGRFpLnDdsDhRWKBDlBjftYk1yTeiLitzRNjAIV_oH9eIlXKzsKghjtnaNfMzqPwCkBEMnt3DDujGQ3aDZxv1nsdy2GMnhN2gm_UaLX5lq_ZP7gtd3RR3deE-3iQw7NQXTPpueJj1fgIxL0RZ0KiTRgWIApsPd2JZxaIujKMkeeV-q8kdrVkOVT0wk03SvqWm2D6x03oeVaIsjnFMmqZRXzNEOQltVHKAHtOtOLRr9XaZNwXpaYpH73a-z90anDF4YN9699rTtTp9krFItczqy_V0M6AR_nn9YT-G544-OwZEaw5XZ6PbpInja8bnlCOwlxqqzrh_BEE_CQTM5mZkBtDncVXF8Fm3X7bGWqBLB1MXi4J6pvCA9S4DVbr3FzX78uFUT-9nSRZN1CEp4Cx23vSTed6NiYsgPgbtZI817_pGnoC77_pephiqw9H9TUtYY99mtXfsXkhRtTz_6ExlUiNyen9Jd7MDhv1UlGo5dq6lS6uTxky0R8lstqNi1l6sH9tXyBg_YFwpAVa_)

<details>
<summary>PlantUML ソース（シーケンス図）</summary>

```plantuml
@startuml
title AI サブプロセス通信シーケンス（Python フォールバック時 / Rust 未ビルド）

participant "C#\n(PythonSubprocessAI)" as CS
participant "Python\n(ai.py)" as PY
participant "alpha_beta.py\n(バックエンド選択)" as AB
participant "alpha_beta_py.py\n(AlphaBetaAI)" as ABPY
participant "evaluator.py\n(評価関数)" as EV
participant "board.py\n(盤面操作)" as BD

CS -> PY : StartNewGame()\n「py -u ai.py」を起動
activate PY

note over AB : import othello_ai_rust → 失敗\nBACKEND = "python" に設定

loop ゲーム進行中
    CS -> PY : stdin 1行 JSON\n{"board":[[...]],"player":1,"depth":5}
    activate PY

    PY -> AB : get_best_move(board, player, depth)
    activate AB

    AB -> ABPY : AlphaBetaAI.get_best_move(board, player, depth)
    activate ABPY

    ABPY -> BD : get_valid_moves(board, player)
    BD --> ABPY : 有効手リスト
    note right of ABPY : ムーブオーダリング\n(WEIGHTS 降順ソート)

    loop アルファベータ探索（深さ優先・再帰）
        ABPY -> BD : make_move(board, row, col, player)
        BD --> ABPY : 着手後の盤面（コピー）

        ABPY -> BD : get_valid_moves(board, next_player)
        BD --> ABPY : 次プレイヤーの有効手

        alt 葉ノード（depth == 0）
            ABPY -> EV : evaluate(board, player)
            activate EV
            EV -> BD : (盤面操作)
            BD --> EV :
            EV --> ABPY : 位置重みスコア + Mobility スコア
            deactivate EV
        else 終局ノード（両者パス）
            ABPY -> EV : evaluate_final(board, player, depth)
            activate EV
            EV --> ABPY : 勝利 10000+石差×100+depth / 敗北 -10000+石差×100-depth / 引き分け 0
            deactivate EV
        end
    end

    ABPY --> AB : (row, col)
    deactivate ABPY

    AB --> PY : (row, col)
    deactivate AB

    PY --> CS : stdout 1行 JSON\n{"row":2,"col":3}
    deactivate PY
end

CS -> PY : EndGame() / 新規ゲーム開始\nstdin を閉じる
PY --> CS : プロセス終了（exit 0）
deactivate PY
@enduml
```

</details>

---

### リクエスト（C# → Python stdin）

```json
{
  "board":   [[int, ...], ...],
  "player":  int,
  "depth":   int,
  "time_ms": int | null,
  "random_margin": int | null
}
```

| フィールド | 型 | 説明 |
|-----------|-----|------|
| `board` | `int[8][8]` | 現在の盤面。各セルの値: `0`=空、`1`=黒、`2`=白 |
| `player` | `int` | AI が担当するプレイヤーの色（`1`=黒、`2`=白） |
| `depth` | `int` | アルファベータ探索の最大深さ（1 以上必須）。難易度に対応（Beginner:1, Easy:2, Normal:5, Hard:10, Expert:12） |
| `time_ms` | `int \| null` | 反復深化探索の時間制限（ミリ秒）。Hard=`8000`、Expert=`15000`、Beginner/Easy/Normal=`null`（固定深さ探索） |
| `random_margin` | `int \| null` | 最善手との評価値の差がこの値以内の手からランダムに選ぶ。`null` または 0〜`2147483647` の整数を指定する（負の値はエラー。上限は Rust 版の `i32` に合わせたもので、超えると Rust 版がエラーになる）。`time_ms` が `null`（固定深さ探索）の場合のみ使い、指定した場合は反復深化の最善手を返す。Beginner/Easy/Normal=`10`、Hard/Expert=`null`（探索の最善手）。Normal 以上で定石に一致した場合は定石が優先され、この値は使わない |

### レスポンス（Python stdout → C#）

**正常時:**
```json
{"row": int, "col": int}
```

`opening`（文字列）は着手後の局面の定石名で、次の場合のみ含まれます。`depth` が 5 以上で、その局面で手順が終わる定石があるか、通る定石が 1 つだけのとき。例: `{"row": 3, "col": 2, "opening": "虎定石"}`

**エラー時:**
```json
{"error": "エラーメッセージ"}
```

| フィールド | 型 | 説明 |
|-----------|-----|------|
| `row` | `int` | 着手先の行（0〜7） |
| `col` | `int` | 着手先の列（0〜7） |

---

## 4. 盤面の表現

盤面は `8×8` の整数配列で表現します。行優先（row-major）です。

```
board[0][0]  board[0][1]  ...  board[0][7]   ← 1行目（上端）
board[1][0]  ...
...
board[7][0]  ...                board[7][7]   ← 8行目（下端）
```

列は左（`col=0`）から右（`col=7`）、行は上（`row=0`）から下（`row=7`）を正とします。

| 値 | 意味 |
|----|------|
| `0` | 空きマス（Empty） |
| `1` | 黒（Black） |
| `2` | 白（White） |

---

## 5. アルゴリズム詳細

> 探索アルゴリズムは **Rust 実装（`Othello.Rust`）と純 Python フォールバック（`alpha_beta_py.py`）で同一**です。以下の擬似コード・式は両者に共通して当てはまり、同じ盤面・深さに対して同じ手を返すことを整合性テスト（`test_parity.py`）で検証しています。

### 5-1. アルファベータ探索

ミニマックス法（Minimax）に **アルファベータ枝刈り** を適用した探索アルゴリズムです。

```
get_best_move(board, player, depth)
  ├─ 有効手を列挙してムーブオーダリングで並び替える
  └─ 各手について _alpha_beta() を呼び出し、最高スコアの手を選択する

_alpha_beta(board, depth, alpha, beta, is_maximizing, ai_player)
  ├─ depth == 0  → evaluate() で評価値を返す（葉ノード）
  ├─ 両者パス   → evaluate_final() で終局評価を返す
  ├─ 現在プレイヤーがパス → is_maximizing を反転して depth-1 で再帰
  ├─ 最大化ターン → alpha を更新、alpha >= beta でベータカット
  └─ 最小化ターン → beta を更新、alpha >= beta でアルファカット
```

**特徴:**
- 深さ優先探索（DFS）
- α（最大化側の下限）/ β（最小化側の上限）を管理して無駄な探索を省略
- パスは深さを消費せずにプレイヤーを入れ替えて継続

### 5-2. ムーブオーダリング

アルファベータ探索の枝刈り効率を高めるため、**着手を事前にソート** してから探索します。

```python
moves.sort(key=lambda m: WEIGHTS[m[0]][m[1]], reverse=True)
```

位置重みテーブル（`WEIGHTS`）の高い手（コーナー・辺など）を優先探索することで、早期に良い手が見つかり、より多くの枝を刈り落とせます。

Rust 実装も同じく位置重みの降順で **安定ソート**します（`moves.sort_by(|a, b| WEIGHTS[b.0][b.1].cmp(&WEIGHTS[a.0][a.1]))`）。安定ソートかつ手の列挙順（行優先）が一致するため、同じ重みの手の並び順も Python と揃い、両実装で同一の手が選ばれます。

反復深化（`get_best_move_timed`）では、前の深さの最善手を先頭に移してから残りを位置重み順に探索します。深さが足りず評価値を使えない TT エントリでも、最善手は並び替えに使います。固定深さ探索は位置重み順のままです。

### 5-3. トランスポジションテーブル（TT）

同一局面の再探索を省略するためのキャッシュです。Zobrist ハッシュを使い、C# 版 `AlphaBetaAI` と同じ意味論で実装されています。

- **キー**: `(盤面の Zobrist ハッシュ, is_maximizing)` のタプル。手番の違いを区別するため `is_maximizing` を含める
- **値**: `(score, depth, NodeType)` のタプル。反復深化では 4 番目に最善手 `best_move` を持つ（窓を改善しなかったノードは以前の手を残し、パスのノードは `None`）
- **生存期間**: 1 回の探索呼び出し（`get_best_move` / `get_best_move_timed` の 1 回分）専用。呼び出しをまたいで永続化しない

| `NodeType` | 意味 | 再利用条件 |
|-----------|------|-----------|
| `EXACT` | αβ窓内で得た正確値 | そのまま返す |
| `LOWER_BOUND` | βカット（fail-high）で得た下界値 | `alpha = max(alpha, score)` |
| `UPPER_BOUND` | αを改善できなかった（fail-low）上界値 | `beta = min(beta, score)` |

Zobrist ハッシュは盤面のみをハッシュ化します（手番はハッシュに含めず、TT キーの `is_maximizing` で区別）。固定シード（`42`）の決定論的乱数テーブルから生成するため、C#/Rust 版と同一のハッシュ列になります。

---

## 6. 評価関数

> 評価ロジック・重みテーブル（`WEIGHTS`）・各係数は **Rust 実装と純 Python 実装で完全に同一**です（`test_parity.py` で検証）。

### 6-1. 中盤評価（`evaluate`）

探索深さが 0 に達した葉ノードで使用します。空きマス数に応じてフェーズ（序盤/中盤/終盤）を切り替え、重みを動的に変化させます。

```
序盤（空きマス > 44）: 位置重みスコア + Mobility スコア × 20
中盤（20 ≤ 空きマス ≤ 44）: 位置重みスコア + Mobility スコア × 10 + Stability スコア × 25 + Frontier スコア × 5
終盤（空きマス < 20）: 石数差 × 10 + 位置重みスコア + Mobility スコア × 10
```

**① 位置重みスコア（全フェーズ共通）**

```
AI の石があるマスの重み合計 − 相手の石があるマスの重み合計
```

位置重みテーブル（`WEIGHTS`）:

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

| マスの種類 | 重み | 理由 |
|-----------|------|------|
| コーナー（4隅） | +100 | 一度取ると取り返せない最重要マス |
| X-square（コーナー斜め隣） | −50 | 取るとコーナーを相手に献上するリスクが高い |
| C-square（コーナー辺隣） | −20 | X-square と同様にリスクが高い |
| 辺（端の行・列） | +10 | 比較的安定しやすい |
| 内側の辺隣 | −2 | 辺を相手に渡す起点になりやすい |
| 中央付近 | +1〜+5 | 序盤の主戦場、終盤では相対的に価値が低下 |

**② Mobility スコア（全フェーズ共通、係数はフェーズにより変動）**

```
AI の有効手数 − 相手の有効手数
```

着手の選択肢が多いほど有利とみなします。序盤は係数 20、中盤・終盤は係数 10 で、序盤ほど選択肢の多さを重視します。

**③ Stability スコア（安定石、中盤のみ）**

`count_stable(board, player)` が、絶対にひっくり返せない石（コーナー起点の flood-fill で 4 軸〈横・縦・斜め2方向〉すべて安定と判定された石）の数を返します。

```
(AI の安定石数 − 相手の安定石数) × 25
```

**④ Frontier スコア（フロンティア、中盤のみ）**

`count_frontier(board, player)` が、空きマスに隣接する石（不安定性の代理指標）の数を返します。フロンティアが少ないほど守りやすい盤面とみなします。

```
(相手のフロンティア数 − AI のフロンティア数) × 5
```

### 6-2. 終局評価（`evaluate_final`）

両者ともに有効手がなくなった終局ノードで使用します。勝敗が同じなら石差を優先し（勝ちは広げ、負けは縮める）、石差も同じなら残り探索深さ `depth` で「早い勝ち」と「遅い負け」を選びます。石差は盤上の石の数の差（空きマスは数えない）で、負けでは負の値です。

| 結果 | 返す値 |
|------|--------|
| AI の石が多い（勝利） | `10000 + 石差×100 + depth` |
| AI の石が少ない（敗北） | `−10000 + 石差×100 − depth` |
| 同数（引き分け） | `0` |

中盤評価値（最大でも数百程度）と桁を大きく離すことで、終局の勝敗を中盤評価より常に優先します。

---

## 7. 難易度設定

難易度は C# 側から `depth` / `time_ms` パラメータとして渡されます。

| 難易度 | 探索方式 | 探索深さ | `time_ms` | 目安計算時間 | 特徴 |
|--------|---------|---------|-----------|------------|------|
| ビギナー | 固定深さ | 1 | `null` | 即座 | 1 手先のみ読む。オセロを始めたばかりの人向け |
| イージー | 固定深さ | 2 | `null` | 即座（〜100ms） | 1〜2 手先のみ読む。初心者向け |
| ノーマル | 固定深さ | 5 | `null` | 1〜2 秒 | 中程度の先読み。一般的なプレイヤーに相当 |
| ハード | 反復深化 | 最大 10 | `8000` | 最大 8 秒 | 深さ 1 から順に探索し時間制限内に最善手を確定。コーナー周辺の戦略を正確に評価できる |
| エキスパート | 反復深化 | 最大 12 | `15000` | 最大 15 秒 | ハードよりさらに深く読む。上級者向け |

- **固定深さ**（Beginner / Easy / Normal）: `random_margin=10` のため `get_candidate_moves(board, player, depth, random_margin)` で候補を求め、その中からランダムに選ぶ（Normal は定石に一致すれば定石を優先）。`random_margin` が `null` の場合は `get_best_move(board, player, depth)` を使用
- **反復深化**（Hard / Expert）: `get_best_move_timed(board, player, depth, time_ms)` を使用。時間切れ前の最深深さの結果を採用する

※ 計算時間は局面の複雑さにより大きく変動します。序盤・終盤は手数が少ないため速く、中盤は手数が多いため遅くなります。

---

## 8. 制約・制限事項

| 項目 | 内容 |
|------|------|
| 応答タイムアウト | 60 秒。これを超えると C# 側がプロセスを強制終了してエラー扱いにする |
| Python バージョン | 3.8 以上必須（`sys.stdin.reconfigure` を使用） |
| AI バックエンド | Rust 拡張（`othello_ai_rust`）があれば使用し、無ければ純 Python に自動フォールバック。生成物（`.pyd`/`.so`）は OS・アーキテクチャ依存のためリポジトリ非同梱（環境ごとにビルド） |
| 実行時の依存 | 純 Python フォールバックは標準ライブラリのみ。Rust 拡張も実行時は追加 pip パッケージ不要（ビルド済みモジュールを import するのみ） |
| ビルド時の依存 | Rust 拡張のビルドには Rust ツールチェーン・maturin・C リンカ（Windows は MSVC `link.exe`）が必要 |
| 状態の保持 | AI はリクエストのたびに盤面を受け取るステートレス設計のため、過去の局面情報は保持しない |
| 並列探索 | 非対応（シングルスレッドの探索。Rust・Python とも同様） |
| 定石・開局データ | 対応（`opening_book.py`。標準記譜法で定義した機械検証済みの定石を起動時に検証し、盤面+手番をキーとする辞書として保持。兎・虎・牛・鼠などを収録し、同じ局面に複数の候補があればランダムに選ぶ。Medium 以上の難易度で `decide_move()` から優先参照し、ヒットしない場合は通常探索にフォールバックする） |

---

## 9. 拡張の方向性

> AI 本体の **Rust 化（高速化）・反復深化（全バックエンド）・評価関数のフェーズ切替（序盤/中盤/終盤 + Stability/Frontier）・定石（Opening Book）は実施済み**です。以下はさらなる改善案で、いずれも Rust 実装（`Othello.AI/Rust`）側で取り組むのが効果的です。

| 改善項目 | 手法 |
|---------|------|
| 探索速度の更なる向上 | Rust 実装へのビットボード化 |
| 強化 | 強化学習による重みテーブルの最適化 |
| 配布の簡素化 | Rust 拡張をプラットフォーム別にビルドして同梱、または `ai.exe` 化（実行環境の Python / Rust 不要化） |
