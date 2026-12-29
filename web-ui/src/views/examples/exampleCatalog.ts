import type { UiLanguage } from "../../bridge/types";
import type { ExampleMacroSpec } from "./exampleTypes";

export function getExampleMacros(lang: UiLanguage): ExampleMacroSpec[] {
  const isTr = lang === "tr";
  const pick = <T,>(enVal: T, trVal: T): T => (isTr ? trVal : enVal);

  const yesVal = pick("yes", "evet");
  const noVal = pick("no", "hayır");
  const emptyVal = pick("(empty)", "(boş)");
  const lines3Val = pick("3 lines", "3 satır");
  const doneVal = pick("Done", "Bitti");
  const stoppedVal = pick("Stopped", "Durduruldu");
  const skippedVal = pick("Skipped", "Atlandı");
  const readyVal = pick("Ready", "Hazır");

  // 1. Ticket & Seat Watcher table rows
  const ticketHeader = pick("Schedule", "Seferler");
  const refreshBtn = pick("Refresh", "Yenile");
  const ticketRowsEmpty = [
    { label: "09:15", detail: pick("Morning route", "Sabah seferi"), metric: "0", status: pick("Full", "Dolu") },
    { label: "14:30", detail: pick("Noon route", "Öğle seferi"), metric: "0", status: pick("Full", "Dolu") },
    { label: "18:45", detail: pick("Evening route", "Akşam seferi"), metric: "0", status: pick("Full", "Dolu") },
    { label: "21:10", detail: pick("Night route", "Gece seferi"), metric: "0", status: pick("Full", "Dolu") }
  ];
  const ticketRowsOpen = [
    { label: "09:15", detail: pick("Morning route", "Sabah seferi"), metric: "0", status: pick("Full", "Dolu") },
    { label: "14:30", detail: pick("Noon route", "Öğle seferi"), metric: "2", status: pick("Open", "Açık"), highlight: true },
    { label: "18:45", detail: pick("Evening route", "Akşam seferi"), metric: "0", status: pick("Full", "Dolu") },
    { label: "21:10", detail: pick("Night route", "Gece seferi"), metric: "0", status: pick("Full", "Dolu") }
  ];

  // 2. Clipboard Cleaner text samples
  const clipInLabel = pick("Clipboard (in)", "Pano (giriş)");
  const clipOutLabel = pick("Clipboard (out)", "Pano (çıkış)");
  const messyText = pick("Report  sum-\n  mary   messy\ntext.", "Rapor  öze-\n  ti   dağınık\nmetin.");
  const cleanText = pick("Report summary messy text.", "Rapor özeti dağınık metin.");

  // 3. Tax / VAT Calculator samples
  const calcInLabel = pick("Clipboard lines", "Pano satırları");
  const calcOutLabel = pick("Summary card", "Özet kartı");
  const calcLineA = pick("Monitor $1,250", "Monitör 1.250 TL");
  const calcLineB = pick("Coffee $480.50", "Kahve 480,50 TL");
  const calcValA = pick("$1,250", "1.250 TL");
  const calcValB = pick("$480.50", "480,50 TL");
  const calcSubA = "1250";
  const calcSubB = pick("480.50", "480,50");
  const calcTaxB = pick("48.05", "48,05");
  const calcTotB = pick("528.55", "528,55");

  // 4. Progress Watcher samples
  const processTitle = pick("Export", "Dışa aktarma");
  const waitingText = pick("Waiting...", "Bekleniyor...");

  // 5. Browser Tab Collector samples
  const tabHost = pick("example.net", "ornek.net");
  const tabUrlA = `${tabHost}/a`;
  const tabUrlB = `${tabHost}/b`;
  const tabUrlSingle = pick("example.net/one", "ornek.net/tek");
  const tabs4 = pick(["Docs", "Plan", "Notes", "Source"], ["Belgeler", "Plan", "Notlar", "Kaynak"]);
  const singleTabName = pick("Single Tab", "Tek Sekme");

  // 6. Approval Threshold Auditor samples
  const auditHeader = pick("Approval Queue", "Onay Kuyruğu");
  const approveBtn = pick("Approve", "Onayla");
  const auditRowsNormal = [
    { label: "#4012", detail: pick("Supplies", "Sarf malzeme"), metric: pick("1,450", "1.450"), status: "Normal" },
    { label: "#4013", detail: pick("License renewal", "Lisans yenileme"), metric: pick("4,200", "4.200"), status: "Normal", highlight: true },
    { label: "#4014", detail: pick("Shipping", "Kargo"), metric: "320", status: "Normal" },
    { label: "#4015", detail: pick("Maintenance", "Bakım"), metric: pick("2,100", "2.100"), status: "Normal" }
  ];
  const auditRowsHigh = [
    { label: "#4012", detail: pick("Supplies", "Sarf malzeme"), metric: pick("1,450", "1.450"), status: "Normal" },
    { label: "#4013", detail: pick("Server purchase", "Sunucu alımı"), metric: pick("18,500", "18.500"), status: pick("Over limit", "Limit üstü"), highlight: true },
    { label: "#4014", detail: pick("Shipping", "Kargo"), metric: "320", status: "Normal" },
    { label: "#4015", detail: pick("Maintenance", "Bakım"), metric: pick("2,100", "2.100"), status: "Normal" }
  ];

  return [
    {
      id: "ticket-watcher",
      title: pick("Ticket & Seat Watcher", "Bilet ve Koltuk Takipçisi"),
      goal: pick(
        "Refreshes a schedule and alerts aloud when a seat opens.",
        "Sefer listesini yeniler ve boş koltuk açıldığında sesli uyarır."
      ),
      tags: [pick("Screen OCR", "Ekran OCR"), pick("Loop", "Döngü")],
      template: "TableWindow",
      traceKind: "loop-ocr",
      directRun: false,
      dimmedIndicesA: [7, 8, 9, 10],
      dimmedIndicesB: [12],
      stepNotes: {
        4: pick(
          "Reads the seat count by offsetting right from the fixed departure time.",
          "Sabit sefer saatinden sağa kayarak değişen koltuk sayısını okur."
        ),
        7: pick(
          "Stops the loop and hands control back to you as soon as a seat opens.",
          "Boş koltuk bulunduğunda döngüyü durdurup kontrolü size devreder."
        ),
        12: pick(
          "Waits briefly and retries if no seats are available yet.",
          "Boş koltuk yoksa kısa süre bekler ve döngüyü yeniden dener."
        )
      },
      whatIf: {
        labelA: pick("0 seats", "0 koltuk"),
        labelB: pick("2 seats", "2 koltuk")
      },
      steps: [
        {
          id: "tw-1",
          stepIndices: [0, 1],
          title: pick("Start loop (max 200 checks)", "Döngüyü başlat (en fazla 200 kontrol)"),
          kindLabel: pick("While loop", "While döngüsü"),
          indent: 0,
          loopRole: "start",
          stateA: {
            roundBadge: "#1 / 200",
            vars: [{ name: "running", value: yesVal, changed: true }],
            scene: { toolbarButton: refreshBtn, rows: ticketRowsEmpty, headerTitle: ticketHeader }
          },
          stateB: {
            roundBadge: "#2 / 200",
            vars: [{ name: "running", value: yesVal, changed: true }],
            scene: { toolbarButton: refreshBtn, rows: ticketRowsOpen, headerTitle: ticketHeader }
          }
        },
        {
          id: "tw-2",
          stepIndices: [2, 3],
          title: pick("Find and click Refresh", "Yenile düğmesini bul ve tıkla"),
          kindLabel: pick("Image click", "Görsel tıklama"),
          indent: 1,
          loopRole: "mid",
          stateA: {
            roundBadge: "#1 / 200",
            cursor: { x: 84, y: 12, clicking: true },
            crosshair: { x: 76, y: 6, w: 16, h: 12, label: refreshBtn },
            vars: [{ name: "running", value: yesVal }],
            scene: { toolbarButton: refreshBtn, toolbarActive: true, rows: ticketRowsEmpty, refreshing: true, headerTitle: ticketHeader }
          },
          stateB: {
            roundBadge: "#2 / 200",
            cursor: { x: 84, y: 12, clicking: true },
            crosshair: { x: 76, y: 6, w: 16, h: 12, label: refreshBtn },
            vars: [{ name: "running", value: yesVal }],
            scene: { toolbarButton: refreshBtn, toolbarActive: true, rows: ticketRowsOpen, refreshing: true, headerTitle: ticketHeader }
          }
        },
        {
          id: "tw-3",
          stepIndices: [4, 5],
          title: pick("Read seat count beside the time", "Saatin yanındaki koltuk sayısını oku"),
          kindLabel: pick("Anchored OCR", "Çapalı OCR"),
          indent: 1,
          loopRole: "mid",
          microNote: pick(
            "Offsets right from the fixed departure time to read the live count.",
            "Sabit sefer saatinden sağa kayarak canlı koltuk sayısını okur."
          ),
          stateA: {
            roundBadge: "#1 / 200",
            loupe: { anchorLabel: "14:30", offsetLabel: "+180 px", scannedText: "0", scanning: true },
            vars: [
              { name: "running", value: yesVal },
              { name: "seat_count", value: "0", changed: true }
            ],
            scene: { toolbarButton: refreshBtn, rows: ticketRowsEmpty, activeRow: 1, headerTitle: ticketHeader }
          },
          stateB: {
            roundBadge: "#2 / 200",
            loupe: { anchorLabel: "14:30", offsetLabel: "+180 px", scannedText: "2", scanning: true },
            vars: [
              { name: "running", value: yesVal },
              { name: "seat_count", value: "2", changed: true }
            ],
            scene: { toolbarButton: refreshBtn, rows: ticketRowsOpen, activeRow: 1, headerTitle: ticketHeader }
          }
        },
        {
          id: "tw-4",
          stepIndices: [6],
          title: pick("Check if seat_count > 0", "seat_count > 0 ise"),
          kindLabel: pick("Condition", "Koşul"),
          indent: 1,
          loopRole: "mid",
          stateA: {
            roundBadge: "#1 / 200",
            compareBridge: { left: "0", op: ">", right: "0", passed: false },
            vars: [
              { name: "running", value: yesVal },
              { name: "seat_count", value: "0", linked: true }
            ],
            scene: { toolbarButton: refreshBtn, rows: ticketRowsEmpty, activeRow: 1, headerTitle: ticketHeader }
          },
          stateB: {
            roundBadge: "#2 / 200",
            compareBridge: { left: "2", op: ">", right: "0", passed: true },
            vars: [
              { name: "running", value: yesVal },
              { name: "seat_count", value: "2", linked: true }
            ],
            scene: { toolbarButton: refreshBtn, rows: ticketRowsOpen, activeRow: 1, headerTitle: ticketHeader }
          }
        },
        {
          id: "tw-5",
          stepIndices: [7, 8, 9, 10],
          title: pick("Show alert, speak, and stop", "Uyarı göster, seslendir ve dur"),
          kindLabel: pick("Handoff", "Devir"),
          indent: 2,
          loopRole: "mid",
          skippedInA: true,
          microNote: pick(
            "Stops the loop and hands control back to you as soon as a seat opens.",
            "Boş koltuk bulunduğunda döngüyü durdurup kontrolü size devreder."
          ),
          stateA: {
            roundBadge: "#1 / 200",
            vars: [
              { name: "running", value: yesVal },
              { name: "seat_count", value: "0" }
            ],
            scene: { toolbarButton: refreshBtn, rows: ticketRowsEmpty, headerTitle: ticketHeader }
          },
          stateB: {
            roundBadge: stoppedVal,
            cursor: { x: 84, y: 12, hidden: true },
            banner: {
              text: pick("2 open seats found — your turn", "2 boş koltuk bulundu — sıra sizde"),
              sound: true,
              handoff: true,
              tone: "ink"
            },
            vars: [
              { name: "running", value: noVal, changed: true },
              { name: "seat_count", value: "2" }
            ],
            scene: {
              toolbarButton: refreshBtn,
              rows: ticketRowsOpen,
              activeRow: 1,
              headerTitle: ticketHeader,
              handoffCta: pick("Select", "Seç")
            }
          }
        },
        {
          id: "tw-6",
          stepIndices: [11, 12, 13],
          title: pick("Wait 4 seconds and repeat", "4 saniye bekle ve tekrarla"),
          kindLabel: pick("Wait", "Bekle"),
          indent: 1,
          loopRole: "end",
          skippedInB: true,
          microNote: pick(
            "Waits briefly and retries if no seats are available yet.",
            "Boş koltuk yoksa kısa süre bekler ve döngüyü yeniden dener."
          ),
          stateA: {
            roundBadge: "#1 → #2",
            delayBar: { fromLabel: "0.0 s", toLabel: "4.0 s" },
            vars: [
              { name: "running", value: yesVal },
              { name: "seat_count", value: "0" }
            ],
            scene: { toolbarButton: refreshBtn, rows: ticketRowsEmpty, headerTitle: ticketHeader }
          },
          stateB: {
            roundBadge: stoppedVal,
            vars: [
              { name: "running", value: noVal },
              { name: "seat_count", value: "2" }
            ],
            scene: { toolbarButton: refreshBtn, rows: ticketRowsOpen, activeRow: 1, headerTitle: ticketHeader }
          }
        }
      ]
    },
    {
      id: "clipboard-cleaner",
      title: pick("Clipboard Text Cleaner", "Pano Metin Temizleyici"),
      goal: pick(
        "Joins broken lines and collapses extra spaces in one step.",
        "Bölünmüş satırları ve fazla boşlukları tek adımda düzeltir."
      ),
      tags: [pick("Clipboard", "Pano"), pick("Text", "Metin")],
      template: "ClipboardPipe",
      traceKind: "clean-pipe",
      directRun: true,
      dimmedIndicesA: [3, 4, 5],
      dimmedIndicesB: [1],
      stepNotes: {
        1: pick(
          "Exits cleanly with no error when the clipboard is empty.",
          "Pano boşsa hata vermeden güvenle çıkış yapar."
        ),
        3: pick(
          "Merges hyphenated line breaks and normalizes spacing.",
          "Tireli satır sonlarını birleştirir ve fazla boşlukları teke indirir."
        )
      },
      whatIf: {
        labelA: pick("Empty clipboard", "Boş pano"),
        labelB: pick("Messy text", "Dağınık metin")
      },
      steps: [
        {
          id: "cc-1",
          stepIndices: [0],
          title: pick("Check if clipboard is empty", "Pano boş mu kontrol et"),
          kindLabel: pick("Condition", "Koşul"),
          indent: 0,
          stateA: {
            compareBridge: { left: "pano", op: "=", right: pick("empty", "boş"), passed: true },
            vars: [{ name: "pano", value: emptyVal, linked: true }],
            scene: {
              topLabel: clipInLabel,
              topText: "",
              lensLabel: pick("Checking content", "İçerik kontrol ediliyor"),
              bottomLabel: clipOutLabel,
              bottomText: ""
            }
          },
          stateB: {
            compareBridge: { left: "pano", op: "=", right: pick("empty", "boş"), passed: false },
            vars: [{ name: "pano", value: lines3Val, linked: true }],
            scene: {
              topLabel: clipInLabel,
              topText: messyText,
              lensLabel: pick("Checking content", "İçerik kontrol ediliyor"),
              bottomLabel: clipOutLabel,
              bottomText: ""
            }
          }
        },
        {
          id: "cc-2",
          stepIndices: [1, 2],
          title: pick("Stop quietly", "Sessizce dur"),
          kindLabel: pick("Early stop", "Erken çıkış"),
          indent: 1,
          skippedInB: true,
          microNote: pick(
            "Exits cleanly with no error when the clipboard is empty.",
            "Pano boşsa hata vermeden güvenle çıkış yapar."
          ),
          stateA: {
            banner: {
              text: pick("No text in clipboard to clean", "Panoda temizlenecek metin yok"),
              tone: "warn"
            },
            vars: [{ name: "pano", value: emptyVal }],
            scene: { topLabel: clipInLabel, topText: "", lensLabel: stoppedVal, bottomLabel: clipOutLabel, bottomText: "" }
          },
          stateB: {
            vars: [{ name: "pano", value: lines3Val }],
            scene: { topLabel: clipInLabel, topText: messyText, lensLabel: readyVal, bottomLabel: clipOutLabel, bottomText: "" }
          }
        },
        {
          id: "cc-3",
          stepIndices: [3],
          title: pick("Clean lines and spacing", "Satırları ve boşlukları temizle"),
          kindLabel: pick("Text cleanup", "Metin temizleme"),
          indent: 0,
          skippedInA: true,
          microNote: pick(
            "Merges hyphenated line breaks and normalizes spacing.",
            "Tireli satır sonlarını birleştirir ve fazla boşlukları teke indirir."
          ),
          stateA: {
            vars: [{ name: "pano", value: emptyVal }],
            scene: { topLabel: clipInLabel, topText: "", lensLabel: skippedVal, bottomLabel: clipOutLabel, bottomText: "" }
          },
          stateB: {
            vars: [
              { name: "pano", value: lines3Val, linked: true },
              { name: "clean_text", value: cleanText, changed: true }
            ],
            scene: {
              topLabel: clipInLabel,
              topText: messyText,
              lensLabel: pick("Cleaning: all", "Temizleniyor: hepsi"),
              lensActive: true,
              bottomLabel: clipOutLabel,
              bottomText: ""
            }
          }
        },
        {
          id: "cc-4",
          stepIndices: [4, 5],
          title: pick("Save clean text to clipboard", "Temiz metni panoya yaz"),
          kindLabel: pick("Clipboard write", "Panoya yaz"),
          indent: 0,
          skippedInA: true,
          stateA: {
            vars: [{ name: "pano", value: emptyVal }],
            scene: { topLabel: clipInLabel, topText: "", lensLabel: skippedVal, bottomLabel: clipOutLabel, bottomText: "" }
          },
          stateB: {
            banner: { text: pick("Clipboard cleaned", "Pano temizlendi"), tone: "ok" },
            vars: [{ name: "clean_text", value: cleanText, linked: true }],
            scene: {
              topLabel: clipInLabel,
              topText: messyText,
              lensLabel: doneVal,
              bottomLabel: clipOutLabel,
              bottomText: cleanText,
              bottomActive: true
            }
          }
        }
      ]
    },
    {
      id: "vat-calculator",
      title: pick("Clipboard Tax Calculator", "Pano KDV Hesaplayıcı"),
      goal: pick(
        "Sums amounts from copied lines and adds a chosen tax rate.",
        "Kopyalanan satırlardaki tutarları toplar ve seçilen KDV oranını ekler."
      ),
      tags: [pick("Math", "Matematik"), pick("Loop", "Döngü")],
      template: "ClipboardPipe",
      traceKind: "calc-pipe",
      directRun: true,
      stepNotes: {
        9: pick(
          "Parses both comma and dot decimal/thousands formats.",
          "Hem virgül hem nokta ondalık/binlik ayırıcılarını tanır."
        )
      },
      whatIf: {
        labelA: calcValA,
        labelB: calcValB
      },
      steps: [
        {
          id: "vc-1",
          stepIndices: [0, 1, 2, 3, 4, 5, 6, 7],
          title: pick("Read clipboard and pick tax rate", "Panoyu oku ve KDV oranını seç"),
          kindLabel: pick("Clipboard + choice", "Pano + seçim"),
          indent: 0,
          stateA: {
            vars: [
              { name: "raw_lines", value: calcValA, changed: true },
              { name: "tax_rate", value: "20", changed: true }
            ],
            scene: {
              topLabel: calcInLabel,
              topText: calcLineA,
              lensLabel: pick("20% tax selected", "%20 KDV seçildi"),
              bottomLabel: calcOutLabel,
              bottomText: ""
            }
          },
          stateB: {
            vars: [
              { name: "raw_lines", value: calcValB, changed: true },
              { name: "tax_rate", value: "10", changed: true }
            ],
            scene: {
              topLabel: calcInLabel,
              topText: calcLineB,
              lensLabel: pick("10% tax selected", "%10 KDV seçildi"),
              bottomLabel: calcOutLabel,
              bottomText: ""
            }
          }
        },
        {
          id: "vc-2",
          stepIndices: [8, 9, 10, 11, 12, 13, 14],
          title: pick("Parse and sum each line", "Her satırdaki sayıyı bul ve topla"),
          kindLabel: pick("Line loop", "Satır döngüsü"),
          indent: 0,
          loopRole: "start",
          microNote: pick(
            "Parses both comma and dot decimal/thousands formats.",
            "Hem virgül hem nokta ondalık/binlik ayırıcılarını tanır."
          ),
          stateA: {
            roundBadge: pick("Line 1", "Satır 1"),
            vars: [
              { name: "amount", value: calcSubA, changed: true },
              { name: "subtotal", value: calcSubA, changed: true, delta: "+1250" },
              { name: "item_count", value: "1", changed: true, delta: "+1" }
            ],
            scene: {
              topLabel: calcInLabel,
              topText: calcLineA,
              lensLabel: pick("Parsed: 1250", "Okunan: 1250"),
              lensActive: true,
              bottomLabel: calcOutLabel,
              bottomText: ""
            }
          },
          stateB: {
            roundBadge: pick("Line 1", "Satır 1"),
            vars: [
              { name: "amount", value: calcSubB, changed: true },
              { name: "subtotal", value: calcSubB, changed: true, delta: pick("+480.50", "+480,50") },
              { name: "item_count", value: "1", changed: true, delta: "+1" }
            ],
            scene: {
              topLabel: calcInLabel,
              topText: calcLineB,
              lensLabel: pick("Parsed: 480.50", "Okunan: 480,50"),
              lensActive: true,
              bottomLabel: calcOutLabel,
              bottomText: ""
            }
          }
        },
        {
          id: "vc-3",
          stepIndices: [15, 16],
          title: pick("Compute tax and grand total", "KDV ve genel toplamı hesapla"),
          kindLabel: pick("Math", "Matematik"),
          indent: 0,
          loopRole: "end",
          stateA: {
            vars: [
              { name: "subtotal", value: calcSubA, linked: true },
              { name: "tax_amount", value: "250", changed: true },
              { name: "grand_total", value: "1500", changed: true }
            ],
            scene: {
              topLabel: calcInLabel,
              topText: calcLineA,
              lensLabel: pick("1250 × 0.20 = 250", "1250 × 0,20 = 250"),
              lensActive: true,
              bottomLabel: calcOutLabel,
              bottomText: ""
            }
          },
          stateB: {
            vars: [
              { name: "subtotal", value: calcSubB, linked: true },
              { name: "tax_amount", value: calcTaxB, changed: true },
              { name: "grand_total", value: calcTotB, changed: true }
            ],
            scene: {
              topLabel: calcInLabel,
              topText: calcLineB,
              lensLabel: pick("480.50 × 0.10 = 48.05", "480,50 × 0,10 = 48,05"),
              lensActive: true,
              bottomLabel: calcOutLabel,
              bottomText: ""
            }
          }
        },
        {
          id: "vc-4",
          stepIndices: [17],
          title: pick("Show summary overlay", "Özeti ekranda göster"),
          kindLabel: pick("On-screen alert", "Ekran uyarısı"),
          indent: 0,
          stateA: {
            banner: {
              text: pick("Sub: 1250 | Tax 20%: 250 | Total: 1500", "Ara: 1250 | KDV %20: 250 | Toplam: 1500"),
              tone: "ink"
            },
            vars: [
              { name: "item_count", value: "1" },
              { name: "tax_amount", value: "250" },
              { name: "grand_total", value: "1500", linked: true }
            ],
            scene: {
              topLabel: calcInLabel,
              topText: calcLineA,
              lensLabel: doneVal,
              bottomLabel: calcOutLabel,
              bottomText: pick("Total: $1,500", "Toplam: 1.500 TL"),
              bottomActive: true
            }
          },
          stateB: {
            banner: {
              text: pick("Sub: 480.50 | Tax 10%: 48.05 | Total: 528.55", "Ara: 480,50 | KDV %10: 48,05 | Toplam: 528,55"),
              tone: "ink"
            },
            vars: [
              { name: "item_count", value: "1" },
              { name: "tax_amount", value: calcTaxB },
              { name: "grand_total", value: calcTotB, linked: true }
            ],
            scene: {
              topLabel: calcInLabel,
              topText: calcLineB,
              lensLabel: doneVal,
              bottomLabel: calcOutLabel,
              bottomText: pick("Total: $528.55", "Toplam: 528,55 TL"),
              bottomActive: true
            }
          }
        }
      ]
    },
    {
      id: "progress-watcher",
      title: pick("Stall-Safe Progress Watcher", "Donma Korumalı İlerleme Takipçisi"),
      goal: pick(
        "Keeps the PC awake and alerts when a job finishes or stalls.",
        "Bilgisayarı uyanık tutar; iş bittiğinde veya donduğunda uyarır."
      ),
      tags: [pick("Screen OCR", "Ekran OCR"), pick("Power", "Güç")],
      template: "ProcessWindow",
      traceKind: "watch-bar",
      directRun: false,
      dimmedIndicesA: [13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24],
      dimmedIndicesB: [8, 9, 10, 11],
      stepNotes: {
        14: pick(
          "Repeated identical percentages increment the stall counter.",
          "Arka arkaya aynı yüzde okunursa donma sayacı artar."
        )
      },
      whatIf: {
        labelA: pick("Progressing", "İlerliyor"),
        labelB: pick("Stalled", "Takıldı")
      },
      steps: [
        {
          id: "pw-1",
          stepIndices: [0, 1, 2, 3, 4, 5, 6],
          title: pick("Keep awake and read progress %", "Uyanık tut ve yüzdeyi oku"),
          kindLabel: pick("Screen OCR", "Ekran OCR"),
          indent: 0,
          loopRole: "start",
          stateA: {
            roundBadge: "#4",
            vars: [
              { name: "percent", value: "100", changed: true },
              { name: "last_percent", value: "82" },
              { name: "stall_count", value: "0" }
            ],
            scene: { windowTitle: processTitle, percent: 100, statusText: pick("Merging files", "Dosyalar birleştiriliyor"), scanning: true }
          },
          stateB: {
            roundBadge: "#4",
            vars: [
              { name: "percent", value: "64", changed: true },
              { name: "last_percent", value: "64" },
              { name: "stall_count", value: "2" }
            ],
            scene: { windowTitle: processTitle, percent: 64, statusText: waitingText, scanning: true }
          }
        },
        {
          id: "pw-2",
          stepIndices: [7],
          title: pick("Check if percent > 99", "percent > 99 ise bitir"),
          kindLabel: pick("Condition", "Koşul"),
          indent: 1,
          loopRole: "mid",
          stateA: {
            compareBridge: { left: "100", op: ">", right: "99", passed: true },
            vars: [{ name: "percent", value: "100", linked: true }],
            scene: { windowTitle: processTitle, percent: 100, statusText: doneVal }
          },
          stateB: {
            compareBridge: { left: "64", op: ">", right: "99", passed: false },
            vars: [{ name: "percent", value: "64", linked: true }],
            scene: { windowTitle: processTitle, percent: 64, statusText: waitingText }
          }
        },
        {
          id: "pw-3",
          stepIndices: [8, 9, 10, 11, 12],
          title: pick("Alert that job completed", "İşin bittiğini bildir"),
          kindLabel: pick("Notification", "Bildirim"),
          indent: 2,
          loopRole: "mid",
          skippedInB: true,
          stateA: {
            banner: { text: pick("Job completed (100%)", "İşlem tamamlandı (%100)"), sound: true, tone: "ok" },
            vars: [
              { name: "percent", value: "100" },
              { name: "running", value: noVal, changed: true }
            ],
            scene: { windowTitle: processTitle, percent: 100, statusText: readyVal }
          },
          stateB: {
            vars: [{ name: "percent", value: "64" }],
            scene: { windowTitle: processTitle, percent: 64, statusText: waitingText }
          }
        },
        {
          id: "pw-4",
          stepIndices: [13, 14, 15, 16, 17, 18],
          title: pick("Count repeated identical values", "Aynı kalan yüzdeleri say"),
          kindLabel: pick("Counter", "Sayaç"),
          indent: 1,
          loopRole: "mid",
          skippedInA: true,
          microNote: pick(
            "Repeated identical percentages increment the stall counter.",
            "Arka arkaya aynı yüzde okunursa donma sayacı artar."
          ),
          stateA: {
            vars: [{ name: "stall_count", value: "0" }],
            scene: { windowTitle: processTitle, percent: 100, statusText: readyVal }
          },
          stateB: {
            compareBridge: { left: "64", op: "=", right: "64", passed: true },
            vars: [
              { name: "percent", value: "64", linked: true },
              { name: "last_percent", value: "64", linked: true },
              { name: "stall_count", value: "3", changed: true, delta: "+1" }
            ],
            scene: { windowTitle: processTitle, percent: 64, statusText: pick("No progress", "İlerleme yok"), stalled: true }
          }
        },
        {
          id: "pw-5",
          stepIndices: [19, 20, 21, 22, 23, 24, 25, 26, 27],
          title: pick("If stall_count > 2, alert and stop", "stall_count > 2 ise uyar ve çık"),
          kindLabel: pick("Alert", "Uyarı"),
          indent: 1,
          loopRole: "end",
          skippedInA: true,
          stateA: {
            vars: [{ name: "running", value: noVal }],
            scene: { windowTitle: processTitle, percent: 100, statusText: readyVal }
          },
          stateB: {
            compareBridge: { left: "3", op: ">", right: "2", passed: true },
            banner: {
              text: pick("Stuck at 64% for 3 checks", "3 kontroldür %64'te takılı kaldı"),
              sound: true,
              handoff: true,
              tone: "warn"
            },
            vars: [
              { name: "stall_count", value: "3", linked: true },
              { name: "running", value: noVal, changed: true }
            ],
            scene: { windowTitle: processTitle, percent: 64, statusText: pick("Stalled", "Takıldı"), stalled: true }
          }
        }
      ]
    },
    {
      id: "tab-collector",
      title: pick("Browser Tab Collector", "Tarayıcı Sekme Toplayıcı"),
      goal: pick(
        "Exports open browser tabs to a Markdown reading list.",
        "Açık tarayıcı sekmelerini Markdown okuma listesine kaydeder."
      ),
      tags: [pick("Browser", "Tarayıcı"), pick("Files", "Dosya")],
      template: "BrowserSplit",
      traceKind: "tab-loop",
      directRun: false,
      stepNotes: {
        7: pick(
          "Stops cleanly when it wraps back to the first tab.",
          "İlk sekmeye geri döndüğünde tekrar eklemeden durur."
        )
      },
      whatIf: {
        labelA: pick("4 tabs", "4 sekme"),
        labelB: pick("1 tab", "1 sekme")
      },
      steps: [
        {
          id: "tc-1",
          stepIndices: [0, 1, 2, 3, 4, 5],
          title: pick("Remember first tab URL", "İlk sekmenin adresini kaydet"),
          kindLabel: pick("Page info", "Sayfa bilgisi"),
          indent: 0,
          loopRole: "start",
          stateA: {
            roundBadge: "1 / 10",
            vars: [
              { name: "first_url", value: tabUrlA, changed: true },
              { name: "saved_count", value: "0" }
            ],
            scene: { tabs: tabs4, activeTab: 0, address: tabUrlA, saved: [] }
          },
          stateB: {
            roundBadge: "1 / 10",
            vars: [
              { name: "first_url", value: tabUrlSingle, changed: true },
              { name: "saved_count", value: "0" }
            ],
            scene: { tabs: [singleTabName], activeTab: 0, address: tabUrlSingle, saved: [] }
          }
        },
        {
          id: "tc-2",
          stepIndices: [11, 12, 13, 14],
          title: pick("Append link and press Ctrl+Tab", "Dosyaya ekle ve Ctrl+Tab bas"),
          kindLabel: pick("File + shortcut", "Dosya + kısayol"),
          indent: 1,
          loopRole: "mid",
          stateA: {
            roundBadge: "2 / 10",
            vars: [
              { name: "first_url", value: tabUrlA },
              { name: "adres", value: tabUrlB, changed: true },
              { name: "saved_count", value: "2", changed: true, delta: "+1" }
            ],
            scene: {
              tabs: tabs4,
              activeTab: 1,
              address: tabUrlB,
              saved: [`- ${tabs4[0]}`, `- ${tabs4[1]}`]
            }
          },
          stateB: {
            roundBadge: "1 / 10",
            vars: [
              { name: "first_url", value: tabUrlSingle },
              { name: "saved_count", value: "1", changed: true, delta: "+1" }
            ],
            scene: {
              tabs: [singleTabName],
              activeTab: 0,
              address: tabUrlSingle,
              saved: [`- ${singleTabName}`]
            }
          }
        },
        {
          id: "tc-3",
          stepIndices: [6, 7, 8, 9, 10],
          title: pick("Break when back at first URL", "İlk adrese dönünce çık"),
          kindLabel: pick("Early exit", "Erken çıkış"),
          indent: 1,
          loopRole: "mid",
          microNote: pick(
            "Stops cleanly when it wraps back to the first tab.",
            "İlk sekmeye geri döndüğünde tekrar eklemeden durur."
          ),
          stateA: {
            roundBadge: pick("Round 5", "Tur 5"),
            compareBridge: { left: tabUrlA, op: "=", right: tabUrlA, passed: true },
            vars: [
              { name: "first_url", value: tabUrlA, linked: true },
              { name: "adres", value: tabUrlA, linked: true },
              { name: "saved_count", value: "4" }
            ],
            scene: {
              tabs: tabs4,
              activeTab: 0,
              address: tabUrlA,
              saved: tabs4.map((t) => `- ${t}`)
            }
          },
          stateB: {
            roundBadge: pick("Round 2", "Tur 2"),
            compareBridge: { left: tabUrlSingle, op: "=", right: tabUrlSingle, passed: true },
            vars: [
              { name: "first_url", value: tabUrlSingle, linked: true },
              { name: "adres", value: tabUrlSingle, linked: true },
              { name: "saved_count", value: "1" }
            ],
            scene: {
              tabs: [singleTabName],
              activeTab: 0,
              address: tabUrlSingle,
              saved: [`- ${singleTabName}`]
            }
          }
        },
        {
          id: "tc-4",
          stepIndices: [15, 16],
          title: pick("Notify how many tabs saved", "Kaydedilen sekme sayısını bildir"),
          kindLabel: pick("Notification", "Bildirim"),
          indent: 0,
          loopRole: "end",
          stateA: {
            banner: {
              text: pick("4 tabs added to reading list", "Okuma listesine 4 sekme eklendi"),
              tone: "ok"
            },
            vars: [{ name: "saved_count", value: "4", linked: true }],
            scene: {
              tabs: tabs4,
              activeTab: 0,
              address: tabUrlA,
              saved: tabs4.map((t) => `- ${t}`)
            }
          },
          stateB: {
            banner: {
              text: pick("1 tab added to reading list", "Okuma listesine 1 sekme eklendi"),
              tone: "ok"
            },
            vars: [{ name: "saved_count", value: "1", linked: true }],
            scene: {
              tabs: [singleTabName],
              activeTab: 0,
              address: tabUrlSingle,
              saved: [`- ${singleTabName}`]
            }
          }
        }
      ]
    },
    {
      id: "approval-auditor",
      title: pick("Approval Threshold Auditor", "Onay Limiti Denetçisi"),
      goal: pick(
        "Auto-approves normal amounts and pauses when over the limit.",
        "Normal tutarları onaylar; limiti aşanlarda durup size sorar."
      ),
      tags: [pick("Anchored OCR", "Çapalı OCR"), pick("Safety", "Güvenlik")],
      template: "TableWindow",
      traceKind: "gate-table",
      directRun: false,
      dimmedIndicesA: [5, 6],
      dimmedIndicesB: [8, 9],
      stepNotes: {
        2: pick(
          "Reads the live amount by offsetting right from the row ID.",
          "Satır kimliğinden sağa kayarak canlı tutarı okur."
        ),
        5: pick(
          "Stops and leaves the decision to you when over the limit.",
          "Limit aşıldığında durur ve kararı size bırakır."
        )
      },
      whatIf: {
        labelA: pick("Normal amount", "Normal tutar"),
        labelB: pick("Over limit", "Limit üstü")
      },
      steps: [
        {
          id: "aa-1",
          stepIndices: [0, 1],
          title: pick("Set limit = 10000 and wait for row", "limit = 10000 yap ve satırı bekle"),
          kindLabel: pick("Setup", "Hazırlık"),
          indent: 0,
          stateA: {
            vars: [{ name: "limit", value: "10000", changed: true }],
            scene: { toolbarButton: approveBtn, rows: auditRowsNormal, activeRow: 1, headerTitle: auditHeader }
          },
          stateB: {
            vars: [{ name: "limit", value: "10000", changed: true }],
            scene: { toolbarButton: approveBtn, rows: auditRowsHigh, activeRow: 1, headerTitle: auditHeader }
          }
        },
        {
          id: "aa-2",
          stepIndices: [2, 3],
          title: pick("Read amount beside row ID", "Satır kimliğinin yanındaki tutarı oku"),
          kindLabel: pick("Anchored OCR", "Çapalı OCR"),
          indent: 0,
          microNote: pick(
            "Reads the live amount by offsetting right from the row ID.",
            "Satır kimliğinden sağa kayarak canlı tutarı okur."
          ),
          stateA: {
            loupe: { anchorLabel: "#4013", offsetLabel: "+180 px", scannedText: pick("4,200", "4.200"), scanning: true },
            vars: [
              { name: "limit", value: "10000" },
              { name: "amount", value: "4200", changed: true }
            ],
            scene: { toolbarButton: approveBtn, rows: auditRowsNormal, activeRow: 1, headerTitle: auditHeader }
          },
          stateB: {
            loupe: { anchorLabel: "#4013", offsetLabel: "+180 px", scannedText: pick("18,500", "18.500"), scanning: true },
            vars: [
              { name: "limit", value: "10000" },
              { name: "amount", value: "18500", changed: true }
            ],
            scene: { toolbarButton: approveBtn, rows: auditRowsHigh, activeRow: 1, headerTitle: auditHeader }
          }
        },
        {
          id: "aa-3",
          stepIndices: [4],
          title: pick("Check if amount > limit", "amount > limit ise"),
          kindLabel: pick("Condition", "Koşul"),
          indent: 0,
          stateA: {
            compareBridge: { left: "4200", op: ">", right: "10000", passed: false },
            vars: [
              { name: "limit", value: "10000", linked: true },
              { name: "amount", value: "4200", linked: true }
            ],
            scene: { toolbarButton: approveBtn, rows: auditRowsNormal, activeRow: 1, headerTitle: auditHeader }
          },
          stateB: {
            compareBridge: { left: "18500", op: ">", right: "10000", passed: true },
            vars: [
              { name: "limit", value: "10000", linked: true },
              { name: "amount", value: "18500", linked: true }
            ],
            scene: { toolbarButton: approveBtn, rows: auditRowsHigh, activeRow: 1, headerTitle: auditHeader }
          }
        },
        {
          id: "aa-4",
          stepIndices: [5, 6],
          title: pick("Pause and wait for your approval", "Dur ve onayınızı bekle"),
          kindLabel: pick("Handoff", "Devir"),
          indent: 1,
          skippedInA: true,
          microNote: pick(
            "Stops and leaves the decision to you when over the limit.",
            "Limit aşıldığında durur ve kararı size bırakır."
          ),
          stateA: {
            vars: [{ name: "amount", value: "4200" }],
            scene: { toolbarButton: approveBtn, rows: auditRowsNormal, activeRow: 1, headerTitle: auditHeader }
          },
          stateB: {
            cursor: { x: 84, y: 12, hidden: true },
            banner: {
              text: pick(
                "High amount ($18,500) — waiting for approval",
                "Yüksek tutar (18.500 TL) — onayınız bekleniyor"
              ),
              sound: true,
              handoff: true,
              tone: "warn"
            },
            vars: [
              { name: "limit", value: "10000" },
              { name: "amount", value: "18500" }
            ],
            scene: {
              toolbarButton: approveBtn,
              rows: auditRowsHigh,
              activeRow: 1,
              headerTitle: auditHeader,
              handoffCta: pick("Review", "İncele")
            }
          }
        },
        {
          id: "aa-5",
          stepIndices: [7, 8, 9, 10],
          title: pick("Otherwise click Approve and log", "Değilse Onayla'ya tıkla ve kaydet"),
          kindLabel: pick("Auto action", "Otomatik işlem"),
          indent: 1,
          skippedInB: true,
          stateA: {
            cursor: { x: 84, y: 12, clicking: true },
            crosshair: { x: 76, y: 6, w: 16, h: 12, label: approveBtn },
            banner: {
              text: pick("Approved and logged to CSV", "Onaylandı ve CSV dosyasına yazıldı"),
              tone: "ok"
            },
            vars: [
              { name: "amount", value: "4200" },
              { name: "clicked", value: yesVal, changed: true }
            ],
            scene: { toolbarButton: approveBtn, toolbarActive: true, rows: auditRowsNormal, activeRow: 1, headerTitle: auditHeader }
          },
          stateB: {
            vars: [{ name: "amount", value: "18500" }],
            scene: { toolbarButton: approveBtn, rows: auditRowsHigh, activeRow: 1, headerTitle: auditHeader }
          }
        }
      ]
    }
  ];
}

export const EXAMPLE_MACROS: ExampleMacroSpec[] = getExampleMacros("en");
