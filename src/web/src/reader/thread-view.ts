// 討論串的卡片清單：依主機的資料呈現卡片、摺疊群組與隱藏郵件的提示，並把使用者的操作送回主機。
// 所有來自主機的文字一律以文字節點或屬性設定，從不解讀為 HTML；郵件內容只成為沙箱框架的文件。
// 同一個討論串再次送來時就地更新：沒有改變的框架保留原狀，不移動捲動位置與鍵盤焦點。

import { frameDocument, type FrameTokens } from './frame';
import { createIcon, type IconName } from './icons';
import type {
  Attachment,
  Card,
  CardAction,
  CardActionId,
  CardChanges,
  CardWarning,
  ColorMode,
  HostMessage,
  Invite,
  InviteActionId,
  InviteAddition,
  InviteCalendar,
  Notice,
  NoticeKind,
  PageMessage,
  ThreadItem,
} from './protocol';
import { inviteCommandIds } from './protocol';
import { stringKeys, type StringKey, type StringTable } from './string-keys';

type ShowThread = Extract<HostMessage, { type: 'showThread' }>;

/** 頁面與外界的接點；測試以替身提供。 */
export interface ViewEnvironment {
  readonly document: Document;
  /** 隱藏郵件提示的容器，位在卡片清單之前。 */
  readonly hiddenBar: HTMLElement;
  /** 卡片清單。 */
  readonly list: HTMLElement;
  /** 受信任頁面的來源，寫進框架文件以允許量測框架內容的高度。 */
  readonly embedderOrigin: string;
  post(message: PageMessage): void;
  /** 在之後的工作中執行，不阻塞目前的工作；delay 以毫秒計。 */
  schedule(task: () => void, delay: number): void;
  readTokens(): FrameTokens;
  /** 觀察框架元素本身的大小；不讀取框架的內容。 */
  readonly frameObserver: { observe(target: Element): void; unobserve(target: Element): void };
  /** 框架開始載入新的文件或被移除時得到通知（信內尋找依此更新各郵件的命中）；不需要時省略。 */
  readonly frameListener?: FrameListener;
}

/** 框架的生命週期：每次指定框架文件與移除框架時通知。 */
export interface FrameListener {
  frameAssigned(frame: HTMLIFrameElement): void;
  frameRemoved(frame: HTMLIFrameElement): void;
}

/** 每個工作最多建立的框架數：一次建立很多框架會讓受信任頁面暫時無法回應。 */
const framesPerSlice = 4;
/**
 * 同時在載入中的框架數上限。每個框架的導覽與載入都要經過瀏覽器與受信任頁面，一百個框架同時載入時，
 * 受信任頁面會有超過半秒無法回應；限制同時載入的數量，前一批載入後才建立下一批。
 */
const maxLoadingFrames = 4;
/** 框架遲遲沒有完成載入（例如框架的程序結束）時，最多等這麼久就不再佔用載入的名額。 */
const frameLoadTimeout = 5000;
/** 框架寬度改變後，等寬度穩定這麼久才重建框架（拖曳窗格分隔線時不會每一步都重建）。 */
const resizeSettleDelay = 200;

const noticeSeverity: Readonly<Record<NoticeKind, 'info' | 'warning'>> = {
  suspicious: 'warning',
  remoteContent: 'info',
  truncated: 'info',
  bodyUnavailable: 'warning',
  dataProblem: 'info',
  converted: 'info',
};

const colorModeClass: Readonly<Record<ColorMode, string>> = {
  theme: 'frame-theme',
  originalOnPaper: 'frame-paper',
  mailAdapts: 'frame-adapts',
};

const attachmentStateKey = {
  notDownloaded: 'notDownloaded',
  downloading: 'downloading',
  downloaded: 'downloaded',
  failed: 'downloadFailed',
} as const;

const cardActionLabel: Readonly<Record<CardActionId, StringKey>> = {
  reply: 'reply',
  replyAll: 'replyAll',
  forward: 'forward',
  more: 'moreActions',
  continueDraft: 'continueDraft',
  discardDraft: 'discardDraft',
  unsubscribe: 'unsubscribe',
};

/** 一般郵件的回覆類動作以圖示按鈕呈現；退訂與草稿的動作是文字按鈕，不需要圖示。 */
const cardActionIcon: Readonly<Partial<Record<CardActionId, IconName>>> = {
  reply: 'reply',
  replyAll: 'replyAll',
  forward: 'forward',
  more: 'dots',
};

export function emptyStrings(): StringTable {
  return Object.fromEntries(stringKeys.map((key) => [key, ''])) as unknown as StringTable;
}

function itemKey(item: ThreadItem): string {
  return item.kind === 'card' ? cardKey(item.messageId) : `group:${item.groupId}`;
}

function cardKey(messageId: string): string {
  return `card:${messageId}`;
}

function toCard(item: Extract<ThreadItem, { kind: 'card' }>): Card {
  const card: Record<string, unknown> = { ...item };
  delete card.kind;
  return card as unknown as Card;
}

/** 依文件順序走訪子孫，找出第一個符合的元素。卡片的元素不多，不需要選擇器。 */
function findDescendant(root: Element, predicate: (element: HTMLElement) => boolean): HTMLElement | undefined {
  const stack: Element[] = [...Array.from(root.children)];
  while (stack.length > 0) {
    const element = stack.shift() as HTMLElement;
    if (predicate(element)) {
      return element;
    }
    stack.unshift(...Array.from(element.children));
  }
  return undefined;
}

function focusKeyOf(element: Element | null): string | undefined {
  return (element as HTMLElement | null)?.dataset.focusKey;
}

/** 檔名分成主檔名與副檔名，讓過長的名稱從中間省略而保留副檔名。 */
function splitFileName(name: string): [string, string] {
  const dot = name.lastIndexOf('.');
  return dot > 0 && name.length - dot <= 10 ? [name.slice(0, dot), name.slice(dot)] : [name, ''];
}

let nextElementId = 0;

/** 頁面內部使用的元素識別碼（只由計數產生，不含任何主機或郵件的資料）。 */
function newElementId(prefix: string): string {
  nextElementId += 1;
  return `${prefix}-${String(nextElementId)}`;
}

type Section = 'header' | 'actions' | 'extras' | 'notices' | 'invite' | 'body' | 'attachments';

interface ItemView {
  readonly key: string;
  readonly element: HTMLElement;
  /** 卡片清單中以方向鍵移動的焦點目標。 */
  readonly rovingButton: HTMLButtonElement;
}

class GroupView implements ItemView {
  readonly key: string;
  readonly element: HTMLLIElement;
  readonly rovingButton: HTMLButtonElement;

  constructor(owner: ThreadView, item: Extract<ThreadItem, { kind: 'group' }>) {
    const document = owner.env.document;
    this.key = itemKey(item);
    this.element = document.createElement('li');
    this.element.className = 'group';
    this.rovingButton = document.createElement('button');
    this.rovingButton.type = 'button';
    this.rovingButton.className = 'group-toggle';
    this.rovingButton.tabIndex = -1;
    this.rovingButton.textContent = item.label;
    this.rovingButton.addEventListener('click', () => {
      owner.post({ type: 'expandGroup', threadId: owner.threadId ?? '', groupId: item.groupId });
    });
    this.element.append(this.rovingButton);
  }

  update(item: Extract<ThreadItem, { kind: 'group' }>): void {
    if (this.rovingButton.textContent !== item.label) {
      this.rovingButton.textContent = item.label;
    }
  }
}

/** 框架目前的文件由哪些輸入組成；任何一項改變就要重建框架文件。 */
interface FrameInputs {
  readonly content: string;
  readonly csp: string;
  readonly colorMode: ColorMode;
  readonly hideQuote: boolean;
  readonly tokens: FrameTokens;
}

function sameInputs(a: FrameInputs, b: FrameInputs): boolean {
  return (
    a.content === b.content &&
    a.csp === b.csp &&
    a.colorMode === b.colorMode &&
    a.hideQuote === b.hideQuote &&
    JSON.stringify(a.tokens) === JSON.stringify(b.tokens)
  );
}

class CardView implements ItemView {
  readonly key: string;
  readonly element: HTMLLIElement;
  readonly rovingButton: HTMLButtonElement;
  card: Card;
  frame: HTMLIFrameElement | null = null;
  /** 指定框架文件時框架的寬度；寬度改變後要重建，因為框架高度只在載入時決定。 */
  frameWidth = 0;
  /** 每次指定框架文件就加一，用來分辨載入的逾時屬於哪一次。 */
  loadGeneration = 0;

  private readonly owner: ThreadView;
  private readonly document: Document;
  private readonly header: HTMLDivElement;
  private readonly actions: HTMLDivElement;
  private readonly extras: HTMLDivElement;
  private readonly notices: HTMLDivElement;
  private readonly invite: HTMLDivElement;
  private readonly body: HTMLDivElement;
  private readonly attachments: HTMLDivElement;
  private slot: HTMLDivElement | null = null;
  private assigned: FrameInputs | null = null;
  private detailsOpen = false;
  /** 使用者在頁面中切換引文後的選擇；沒有切換過時依主機的預設值。 */
  private quoteHiddenByUser: boolean | null = null;
  private readonly rendered: Record<Section, string> = { header: '', actions: '', extras: '', notices: '', invite: '', body: '', attachments: '' };

  constructor(owner: ThreadView, card: Card) {
    this.owner = owner;
    this.document = owner.env.document;
    this.key = cardKey(card.messageId);
    this.card = card;
    this.element = this.document.createElement('li');
    this.element.className = 'card';
    this.header = this.create('div', 'card-header');
    this.rovingButton = this.create('button', 'card-toggle');
    this.rovingButton.type = 'button';
    this.rovingButton.tabIndex = -1;
    this.rovingButton.dataset.focusKey = 'toggle';
    this.rovingButton.addEventListener('click', () => {
      this.onToggle();
    });
    this.actions = this.create('div', 'card-actions');
    this.extras = this.create('div', 'card-extras');
    this.notices = this.create('div', 'notices');
    this.invite = this.create('div', 'invite');
    this.body = this.create('div', 'card-body');
    this.attachments = this.create('div', 'attachments');
    this.header.append(this.rovingButton, this.actions, this.extras);
    this.element.append(this.header, this.notices, this.invite, this.body, this.attachments);
    this.render(true);
  }

  update(card: Card): void {
    this.card = card;
    this.render(false);
  }

  /** 介面字串改變後重新產生所有文字；框架保留原狀，只更新它與引文按鈕的名稱。 */
  refreshText(): void {
    this.render(true);
    const strings = this.owner.strings;
    if (this.frame !== null) {
      this.frame.title = strings.messageContent;
    }
    const quote = findDescendant(this.body, (element) => element.dataset.focusKey === 'quote');
    if (quote !== undefined) {
      quote.title = strings.quotedText;
      quote.setAttribute('aria-label', strings.quotedText);
    }
  }

  needsFrame(): boolean {
    return this.card.expanded && !this.card.draft && this.card.body?.kind === 'frame' && this.element.isConnected;
  }

  /** 框架還沒建立，或目前的文件已不符合最新的輸入。 */
  frameIsStale(tokens: FrameTokens): boolean {
    const inputs = this.frameInputs(tokens);
    return this.frame === null || this.assigned === null || inputs === null || !sameInputs(this.assigned, inputs);
  }

  /** 要求在下一次重建時重新指定框架文件（例如寬度已改變）。 */
  invalidateFrame(): void {
    this.assigned = null;
  }

  /**
   * 建立框架並插入文件，但還不指定框架文件。空的 sandbox 屬性不授與任何能力：不能執行指令碼、送出表單、
   * 開新視窗、導覽頂層、鎖定指標、下載，也沒有同源權限；屬性必須在框架插入文件前設定，導覽開始時才會套用。
   */
  insertFrame(): void {
    if (this.frame !== null || this.slot === null) {
      return;
    }
    const frame = this.document.createElement('iframe');
    frame.setAttribute('sandbox', '');
    frame.referrerPolicy = 'no-referrer';
    frame.title = this.owner.strings.messageContent;
    frame.dataset.messageId = this.card.messageId;
    frame.dataset.frameState = 'blank';
    this.slot.append(frame);
    // 插入時框架會先同步載入空白文件並觸發一次 load，所以載入事件在插入之後才登記
    frame.addEventListener('load', () => {
      if (frame.dataset.frameState === 'loading') {
        frame.dataset.frameState = 'loaded';
        this.owner.frameSettled(this);
      }
    });
    this.frame = frame;
    this.owner.trackFrame(frame, this);
  }

  /** 讀取框架的寬度。插入之後的第一次讀取會強制排版，讓框架在指定文件之前就有寬度。 */
  measureFrame(): void {
    if (this.frame !== null) {
      this.frameWidth = this.frame.getBoundingClientRect().width;
    }
  }

  /**
   * 指定框架文件。框架必須已經插入文件並完成排版：框架在獨立程序時，若框架文件在框架取得寬度之前就開始排版，
   * frame-sizing 會依幾乎為零的寬度（或尚未有內容的文件）決定高度，之後也不再修正；同一程序的框架不受影響。
   */
  assignFrame(tokens: FrameTokens): void {
    const inputs = this.frameInputs(tokens);
    if (this.frame === null || inputs === null) {
      return;
    }
    this.assigned = inputs;
    this.frame.dataset.frameState = 'loading';
    this.loadGeneration += 1;
    this.owner.frameLoading(this);
    this.owner.env.frameListener?.frameAssigned(this.frame);
    // 郵件 HTML 只成為框架自己的文件內容，從不插入受信任頁面的文件
    this.frame.srcdoc = frameDocument({ ...inputs, embedderOrigin: this.owner.env.embedderOrigin });
  }

  removeFrame(): void {
    if (this.frame !== null) {
      this.owner.env.frameListener?.frameRemoved(this.frame);
      this.owner.untrackFrame(this.frame);
      this.frame.remove();
      this.frame = null;
    }
    this.assigned = null;
    this.owner.frameSettled(this);
  }

  /** 卡片移動位置前先移除框架：框架離開文件就會失去它的文件，回到文件時必須依正確的順序重建。 */
  detachFrame(): void {
    this.removeFrame();
  }

  private frameInputs(tokens: FrameTokens): FrameInputs | null {
    const body = this.card.body;
    if (body?.kind !== 'frame') {
      return null;
    }
    return {
      content: body.frameContent,
      csp: body.frameCsp,
      colorMode: body.colorMode,
      hideQuote: body.hasQuote && (this.quoteHiddenByUser ?? body.quoteCollapsed),
      tokens,
    };
  }

  private create<K extends keyof HTMLElementTagNameMap>(tag: K, className?: string, text?: string): HTMLElementTagNameMap[K] {
    const element = this.document.createElement(tag);
    if (className !== undefined) {
      element.className = className;
    }
    if (text !== undefined) {
      element.textContent = text;
    }
    return element;
  }

  private icon(name: IconName): SVGSVGElement {
    return createIcon(this.document, name);
  }

  private onToggle(): void {
    const { card } = this;
    if (card.expanded && !card.collapsible) {
      return;
    }
    this.owner.post({ type: 'toggleCard', messageId: card.messageId, expanded: !card.expanded });
  }

  /** 重建一個區塊；鍵盤焦點原本在區塊內時，移到重建後對應的元素（找不到時回到卡片的標頭）。 */
  private rebuild(section: HTMLElement, build: () => void): void {
    const active = this.document.activeElement;
    const key = active !== null && section.contains(active) ? focusKeyOf(active) : undefined;
    build();
    if (key !== undefined) {
      const target = findDescendant(this.element, (element) => element.dataset.focusKey === key) ?? this.rovingButton;
      target.focus({ preventScroll: true });
    }
  }

  private render(force: boolean): void {
    const { card } = this;
    this.element.dataset.messageId = card.messageId;
    this.element.classList.toggle('expanded', card.expanded);
    const sections: [Section, string, () => void][] = [
      ['header', JSON.stringify([card.expanded, card.collapsible, card.draft, card.conflict, card.sender, card.senderAddress, card.avatar, card.snippet, card.hasAttachments, card.warnings, card.time, card.fullTime]), () => {
        this.renderToggle();
      }],
      ['actions', JSON.stringify([card.expanded, card.draft, card.draft ? [] : card.actions]), () => {
        this.rebuild(this.actions, () => {
          this.renderActions();
        });
      }],
      ['extras', JSON.stringify([card.expanded, card.draft, card.recipients, card.details, this.detailsOpen, card.draft ? [card.snippet, card.actions] : null]), () => {
        this.rebuild(this.extras, () => {
          this.renderExtras();
        });
      }],
      ['notices', JSON.stringify([card.expanded, card.notices]), () => {
        this.rebuild(this.notices, () => {
          this.renderNotices();
        });
      }],
      ['invite', JSON.stringify([card.expanded, card.draft, card.invite]), () => {
        this.rebuild(this.invite, () => {
          this.renderInvite();
        });
      }],
      ['body', JSON.stringify(this.bodyShape()), () => {
        this.rebuild(this.body, () => {
          this.renderBody();
        });
      }],
      ['attachments', JSON.stringify([card.expanded, card.attachments]), () => {
        this.rebuild(this.attachments, () => {
          this.renderAttachments();
        });
      }],
    ];
    // 強制重畫時（字串改變）框架不重建：框架文件與介面字串無關，名稱由 refreshText 就地更新
    const keepFrame = this.card.expanded && !this.card.draft && this.card.body?.kind === 'frame';
    for (const [name, key, draw] of sections) {
      if ((force && !(name === 'body' && keepFrame && this.rendered.body === key)) || this.rendered[name] !== key) {
        this.rendered[name] = key;
        draw();
      }
    }
  }

  /** 內文區的結構；框架的內容改變不算結構改變（框架保留，只重新指定文件）。 */
  private bodyShape(): unknown {
    const { body, expanded, draft } = this.card;
    if (!expanded || draft) {
      return null;
    }
    if (body?.kind === 'frame') {
      return ['frame', body.colorMode, body.hasQuote, body.hasQuote && (this.quoteHiddenByUser ?? body.quoteCollapsed)];
    }
    return body ?? ['loading'];
  }

  private renderToggle(): void {
    const { card } = this;
    const strings = this.owner.strings;
    const parts: Node[] = [];
    if (card.expanded) {
      const avatar = this.create('span', `avatar ${card.avatar.color}`, card.avatar.text);
      avatar.setAttribute('aria-hidden', 'true');
      const who = this.create('span', 'who');
      who.append(this.create('span', 'sender', card.sender));
      if (card.senderAddress !== '') {
        who.append(this.create('span', 'address', card.senderAddress));
      }
      if (card.warnings.length > 0) {
        who.append(this.warningList(card.warnings));
      }
      parts.push(avatar, who);
    } else {
      parts.push(this.create('span', 'sender', card.sender), this.create('span', 'snippet', card.snippet));
      if (card.hasAttachments) {
        const indicator = this.create('span', 'attachment-indicator');
        indicator.append(this.icon('paperclip'), this.create('span', 'visually-hidden', strings.hasAttachments));
        parts.push(indicator);
      }
      if (card.warnings.length > 0) {
        parts.push(this.warningIndicator(card.warnings));
      }
    }
    if (card.draft) {
      parts.push(this.create('span', 'draft-tag', strings.draft));
    }
    if (card.conflict !== null) {
      parts.push(this.create('span', 'conflict-tag', card.conflict));
    }
    const time = this.create('span', 'time', card.time);
    time.title = card.fullTime;
    parts.push(time);
    this.rovingButton.replaceChildren(...parts);
    this.rovingButton.setAttribute('aria-expanded', String(card.expanded));
    if (card.expanded && !card.collapsible) {
      this.rovingButton.setAttribute('aria-disabled', 'true');
    } else {
      this.rovingButton.removeAttribute('aria-disabled');
    }
  }

  /** 展開時寄件者之下的警示：每則是警示圖示加上文字，輔助技術先讀到「警告」。 */
  private warningList(warnings: readonly CardWarning[]): HTMLElement {
    const list = this.create('span', 'card-warnings');
    for (const warning of warnings) {
      const item = this.create('span', 'card-warning');
      item.dataset.kind = warning.kind;
      item.append(this.icon('warning'), this.create('span', 'visually-hidden', this.owner.strings.noticeWarning), this.create('span', undefined, warning.text));
      list.append(item);
    }
    return list;
  }

  /** 摺疊時只有一個警示圖示：文字作為提示，並以隱藏的文字提供給輔助技術。 */
  private warningIndicator(warnings: readonly CardWarning[]): HTMLElement {
    const texts = warnings.map((warning) => warning.text);
    const indicator = this.create('span', 'warning-indicator');
    indicator.title = texts.join('\n');
    indicator.append(this.icon('warning'), this.create('span', 'visually-hidden', [this.owner.strings.noticeWarning, ...texts].join(' ')));
    return indicator;
  }

  /** 一般郵件展開時，標頭右側的退訂、回覆、全部回覆、轉寄與「更多」。草稿的動作在草稿卡片的內容中。 */
  private renderActions(): void {
    const { card } = this;
    if (!card.expanded || card.draft || card.actions.length === 0) {
      this.actions.replaceChildren();
      this.actions.removeAttribute('role');
      this.actions.removeAttribute('aria-label');
      return;
    }
    this.actions.setAttribute('role', 'group');
    this.actions.setAttribute('aria-label', this.owner.strings.messageActions);
    this.actions.replaceChildren(...card.actions.map((action) => this.actionButton(action)));
  }

  /**
   * 一個卡片動作的按鈕。不可用的按鈕不設為停用：停用的按鈕無法以鍵盤到達，使用者就讀不到原因；
   * 改以 aria-disabled 與提示文字表達，按下時仍送給主機，由主機說明原因而不執行。
   */
  private actionButton(action: CardAction): HTMLButtonElement {
    const label = this.owner.strings[cardActionLabel[action.id]];
    const icon = cardActionIcon[action.id];
    const button = this.create('button', icon === undefined ? 'button card-action-text' : 'card-action');
    button.type = 'button';
    button.dataset.focusKey = `action:${action.id}`;
    button.dataset.action = action.id;
    if (icon === undefined) {
      button.textContent = label;
    } else {
      button.setAttribute('aria-label', label);
      button.append(this.icon(icon));
    }
    if (action.id === 'more') {
      button.setAttribute('aria-haspopup', 'menu');
    }
    if (action.unavailableReason === null) {
      button.title = label;
    } else {
      button.title = action.unavailableReason;
      button.setAttribute('aria-disabled', 'true');
      button.setAttribute('aria-description', action.unavailableReason);
    }
    button.addEventListener('click', () => {
      this.owner.post({ type: 'cardAction', messageId: this.card.messageId, action: action.id });
    });
    return button;
  }

  /** 展開的草稿卡片：收件者、摘要與動作；不下載也不顯示內文。 */
  private renderDraftExtras(): void {
    const { card } = this;
    const parts: HTMLElement[] = [];
    if (card.recipients !== '') {
      parts.push(this.create('p', 'draft-recipients', card.recipients));
    }
    if (card.snippet !== '') {
      parts.push(this.create('p', 'draft-snippet', card.snippet));
    }
    if (card.actions.length > 0) {
      const actions = this.create('div', 'draft-actions');
      actions.setAttribute('role', 'group');
      actions.setAttribute('aria-label', this.owner.strings.messageActions);
      actions.append(...card.actions.map((action) => this.actionButton(action)));
      parts.push(actions);
    }
    this.extras.replaceChildren(...parts);
  }

  private renderExtras(): void {
    const { card } = this;
    if (card.expanded && card.draft) {
      this.renderDraftExtras();
      return;
    }
    if (!card.expanded || card.recipients === '') {
      this.extras.replaceChildren();
      return;
    }
    const detailsId = newElementId('details');
    const recipients = this.create('button', 'recipients', card.recipients);
    recipients.type = 'button';
    recipients.dataset.focusKey = 'recipients';
    recipients.setAttribute('aria-expanded', String(this.detailsOpen));
    recipients.setAttribute('aria-controls', detailsId);
    recipients.addEventListener('click', () => {
      this.detailsOpen = !this.detailsOpen;
      this.owner.post({ type: 'detailsToggled', messageId: card.messageId, open: this.detailsOpen });
      this.render(false);
    });
    const details = this.create('dl', 'details');
    details.id = detailsId;
    details.hidden = !this.detailsOpen;
    details.setAttribute('aria-label', this.owner.strings.detailsLabel);
    for (const row of card.details) {
      details.append(this.create('dt', undefined, row.label), this.create('dd', undefined, row.value));
    }
    this.extras.replaceChildren(recipients, details);
  }

  private renderNotices(): void {
    const { card } = this;
    if (!card.expanded || card.draft) {
      this.notices.replaceChildren();
      return;
    }
    this.notices.replaceChildren(...card.notices.map((notice) => this.renderNotice(notice)));
  }

  private renderNotice(notice: Notice): HTMLElement {
    const strings = this.owner.strings;
    const severity = noticeSeverity[notice.kind];
    const box = this.create('div', `notice notice-${severity}`);
    box.dataset.kind = notice.kind;
    const content = this.create('div', 'notice-content');
    const text = this.create('p', 'notice-text');
    text.append(
      this.create('span', 'visually-hidden', severity === 'warning' ? strings.noticeWarning : strings.noticeInfo),
      this.create('span', undefined, notice.text),
    );
    content.append(text);
    if (notice.details.length > 0) {
      const details = this.create('ul', 'notice-details');
      details.append(...notice.details.map((detail) => this.create('li', undefined, detail)));
      content.append(details);
    }
    box.append(this.icon(severity), content);
    if (notice.actions.length > 0) {
      const actions = this.create('div', 'notice-actions');
      for (const action of notice.actions) {
        const button = this.create('button', 'button', action.label);
        button.type = 'button';
        button.dataset.focusKey = `notice:${notice.kind}:${action.id}`;
        button.addEventListener('click', () => {
          this.owner.post({ type: 'noticeAction', messageId: this.card.messageId, kind: notice.kind, action: action.id });
        });
        actions.append(button);
      }
      box.append(actions);
    }
    return box;
  }

  /**
   * 郵件中的會議邀請，在內文上方：種類、標題、資料列、說明、較新版本的提示、行事曆（已在行事曆中、時間衝突）、
   * 回覆（旁邊是「同時加入行事曆」與行事曆的選擇）與匯出。
   * 按鈕只送出動作的名稱或清單中的位置；地點的網址、行事曆中的事件與回覆的內容都由主機依它自己的資料決定。
   */
  private renderInvite(): void {
    const { card } = this;
    const invite = card.invite;
    if (!card.expanded || card.draft || invite === null) {
      this.invite.replaceChildren();
      this.invite.className = 'invite';
      this.invite.removeAttribute('role');
      this.invite.removeAttribute('aria-label');
      return;
    }
    this.invite.className = `invite invite-${invite.method}`;
    this.invite.setAttribute('role', 'region');
    this.invite.setAttribute('aria-label', invite.label);
    const head = this.create('p', 'invite-method');
    head.append(this.icon('calendar'), this.create('span', undefined, invite.methodText));
    const parts: HTMLElement[] = [head, this.create('p', invite.cancelled ? 'invite-title invite-cancelled' : 'invite-title', invite.title)];
    if (invite.rows.length > 0) {
      parts.push(this.renderInviteRows(invite));
    }
    parts.push(...invite.notes.map((note) => this.create('p', 'invite-note', note)));
    if (invite.newer !== null) {
      const newer = this.create('p', 'invite-newer');
      newer.append(this.create('span', undefined, invite.newer.text));
      if (invite.newer.actionLabel !== null) {
        newer.append(this.inviteButton('link-button', invite.newer.actionLabel, 'showNewer'));
      }
      parts.push(newer);
    }
    if (invite.calendar !== null) {
      parts.push(...this.renderInviteCalendar(invite.calendar));
    }
    const actions = this.create('div', 'invite-actions');
    if (invite.answers.length > 0) {
      const answers = this.create('div', 'invite-answers');
      answers.setAttribute('role', 'group');
      answers.setAttribute('aria-label', invite.answersLabel);
      for (const answer of invite.answers) {
        const button = this.inviteButton(answer.selected ? 'button invite-answer selected' : 'button invite-answer', answer.label, answer.id);
        button.setAttribute('aria-pressed', String(answer.selected));
        if (invite.busy) {
          button.setAttribute('aria-disabled', 'true');
        }
        answers.append(button);
      }
      actions.append(answers);
      if (invite.calendar?.add) {
        actions.append(this.renderInviteAddition(invite.calendar.add, invite.busy));
      }
    }
    for (const command of invite.commands) {
      const button = this.inviteButton('button invite-command', command.label, command.id);
      if (invite.busy) {
        button.setAttribute('aria-disabled', 'true');
      }
      actions.append(button);
    }
    actions.append(this.inviteButton('button invite-export', invite.exportLabel, 'export'));
    parts.push(actions);
    this.invite.replaceChildren(...parts);
  }

  /** 已在行事曆中（含「尚未同步」與副本較舊的說明）與時間衝突的清單；按下衝突的標題在行事曆中檢視它。 */
  private renderInviteCalendar(calendar: InviteCalendar): HTMLElement[] {
    const parts: HTMLElement[] = [];
    if (calendar.copy !== null) {
      const copy = this.create('p', 'invite-calendar');
      copy.append(this.create('span', undefined, calendar.copy.text));
      if (calendar.copy.status !== null) {
        copy.append(this.create('span', 'invite-calendar-status', calendar.copy.status));
      }
      if (calendar.copy.actionLabel !== null) {
        copy.append(this.inviteButton('link-button', calendar.copy.actionLabel, 'showInCalendar'));
      }
      parts.push(copy);
      if (calendar.copy.outdated !== null) {
        parts.push(this.create('p', 'invite-note', calendar.copy.outdated));
      }
    }
    if (calendar.conflicts !== null) {
      const conflicts = this.create('div', 'invite-conflicts');
      conflicts.append(this.create('p', undefined, calendar.conflicts.text));
      const items = this.create('ul');
      calendar.conflicts.items.forEach((item, index) => {
        const entry = this.create('li');
        const button = this.create('button', 'link-button', item.title);
        button.type = 'button';
        button.dataset.focusKey = `invite:conflict:${String(index)}`;
        button.addEventListener('click', () => {
          this.owner.post({ type: 'inviteConflict', messageId: this.card.messageId, index });
        });
        entry.append(button, this.create('span', 'invite-conflict-time', item.time));
        items.append(entry);
      });
      conflicts.append(items);
      parts.push(conflicts);
    }
    return parts;
  }

  /** 「同時加入行事曆」的核取方塊與行事曆的選擇：任一個改變時送出兩者目前的值，主機重新產生卡片。 */
  private renderInviteAddition(add: InviteAddition, busy: boolean): HTMLElement {
    const box = this.create('div', 'invite-add');
    const label = this.create('label', 'invite-add-check');
    const check = this.create('input');
    check.type = 'checkbox';
    check.checked = add.checked;
    check.disabled = busy;
    check.dataset.focusKey = 'invite:add';
    label.append(check, this.create('span', undefined, add.label));
    const select = this.create('select', 'invite-add-calendar');
    select.setAttribute('aria-label', add.calendarLabel);
    select.dataset.focusKey = 'invite:calendar';
    select.disabled = busy || !add.checked;
    for (const calendar of add.calendars) {
      const option = this.create('option', undefined, calendar.name);
      option.value = calendar.id;
      option.selected = calendar.selected;
      select.append(option);
    }
    const post = (): void => {
      this.owner.post({ type: 'inviteCalendar', messageId: this.card.messageId, add: check.checked, calendarId: select.value });
    };
    check.addEventListener('change', post);
    select.addEventListener('change', post);
    box.append(label, select);
    return box;
  }

  private renderInviteRows(invite: Invite): HTMLElement {
    const rows = this.create('dl', 'invite-rows');
    for (const row of invite.rows) {
      const value = this.create('dd');
      if (row.link) {
        value.append(this.inviteButton('link-button', row.value, 'openLocation'));
      } else {
        value.textContent = row.value;
      }
      rows.append(this.create('dt', undefined, row.label), value);
    }
    return rows;
  }

  /** 邀請卡片上的按鈕；回覆或行事曆的動作進行中時，回覆與行事曆的按鈕不再送出（頁面不重複送出，主機也會忽略）。 */
  private inviteButton(className: string, label: string, action: InviteActionId): HTMLButtonElement {
    const button = this.create('button', className, label);
    button.type = 'button';
    button.dataset.focusKey = `invite:${action}`;
    button.addEventListener('click', () => {
      const busy = this.card.invite?.busy ?? false;
      if (busy && (action === 'accept' || action === 'tentative' || action === 'decline' || (inviteCommandIds as readonly string[]).includes(action))) {
        return;
      }
      this.owner.post({ type: 'inviteAction', messageId: this.card.messageId, action });
    });
    return button;
  }

  private renderBody(): void {
    const { body, expanded, draft } = this.card;
    this.removeFrame();
    this.slot = null;
    if (!expanded || draft) {
      this.body.replaceChildren();
      return;
    }
    if (body === null || body.kind === 'loading') {
      const skeleton = this.create('div', 'skeleton');
      skeleton.setAttribute('role', 'status');
      skeleton.append(this.create('span', 'visually-hidden', this.owner.strings.loading));
      for (let line = 0; line < 3; line++) {
        const bar = this.create('span', 'skeleton-line');
        bar.setAttribute('aria-hidden', 'true');
        skeleton.append(bar);
      }
      const parts: HTMLElement[] = [skeleton];
      if (body?.text != null) {
        parts.push(this.create('p', 'body-note', body.text));
      }
      this.body.replaceChildren(...parts);
      return;
    }
    if (body.kind === 'message') {
      this.body.replaceChildren(this.create('p', 'body-message', body.text));
      return;
    }
    this.slot = this.create('div', `frame-slot ${colorModeClass[body.colorMode]}`);
    const parts: HTMLElement[] = [this.slot];
    if (body.hasQuote) {
      const hidden = this.quoteHiddenByUser ?? body.quoteCollapsed;
      const toggle = this.create('button', 'quote-toggle');
      toggle.type = 'button';
      toggle.dataset.focusKey = 'quote';
      toggle.title = this.owner.strings.quotedText;
      toggle.setAttribute('aria-label', this.owner.strings.quotedText);
      toggle.setAttribute('aria-expanded', String(!hidden));
      toggle.append(this.icon('dots'));
      toggle.addEventListener('click', () => {
        this.toggleQuote();
      });
      parts.push(toggle);
    }
    this.body.replaceChildren(...parts);
  }

  /**
   * 引文的切換在頁面內進行：以新的樣式重建這封郵件的框架文件，不等主機。切換之後告知主機，
   * 列印與之後送來的內文才會與畫面上相同。
   */
  private toggleQuote(): void {
    const body = this.card.body;
    if (body?.kind !== 'frame') {
      return;
    }
    this.quoteHiddenByUser = !(this.quoteHiddenByUser ?? body.quoteCollapsed);
    this.owner.post({ type: 'quoteToggled', messageId: this.card.messageId, expanded: !this.quoteHiddenByUser });
    // 只更新按鈕的狀態而不重建內文區，框架因此留在原處（已完成排版），可以直接重新指定框架文件
    this.rendered.body = JSON.stringify(this.bodyShape());
    const toggle = findDescendant(this.body, (element) => element.dataset.focusKey === 'quote');
    toggle?.setAttribute('aria-expanded', String(!this.quoteHiddenByUser));
    if (this.frame !== null) {
      this.assignFrame(this.owner.tokens);
    }
  }

  private renderAttachments(): void {
    const { card } = this;
    const strings = this.owner.strings;
    if (!card.expanded || card.draft || card.attachments.length === 0) {
      this.attachments.replaceChildren();
      this.attachments.removeAttribute('role');
      this.attachments.removeAttribute('aria-label');
      return;
    }
    this.attachments.setAttribute('role', 'region');
    this.attachments.setAttribute('aria-label', strings.attachments);
    const list = this.create('ul', 'attachment-list');
    list.append(...card.attachments.map((attachment) => this.renderAttachment(attachment)));
    const parts: HTMLElement[] = [list];
    if (card.attachments.length >= 2) {
      const saveAll = this.create('button', 'button save-all', strings.saveAllAttachments);
      saveAll.type = 'button';
      saveAll.dataset.focusKey = 'save-all';
      saveAll.addEventListener('click', () => {
        this.owner.post({ type: 'saveAllAttachments', messageId: this.card.messageId });
      });
      parts.push(saveAll);
    }
    this.attachments.replaceChildren(...parts);
  }

  private renderAttachment(attachment: Attachment): HTMLElement {
    const strings = this.owner.strings;
    const messageId = this.card.messageId;
    const item = this.create('li', `attachment attachment-${attachment.state}`);
    const nameId = newElementId('attachment-name');
    const metaId = newElementId('attachment-meta');

    const open = this.create('button', 'attachment-open');
    open.type = 'button';
    open.dataset.focusKey = `attachment:${attachment.id}:open`;
    open.title = strings.openAttachment;
    open.setAttribute('aria-describedby', metaId);
    const [stem, extension] = splitFileName(attachment.name);
    const name = this.create('span', 'attachment-name');
    name.id = nameId;
    name.title = attachment.name;
    name.append(this.create('span', 'attachment-stem', stem), this.create('span', 'attachment-extension', extension));
    open.append(this.icon(attachment.icon), name);
    open.addEventListener('click', () => {
      this.owner.post({ type: 'attachmentAction', messageId, attachmentId: attachment.id, action: 'open' });
    });

    const meta = this.create('span', 'attachment-meta');
    meta.id = metaId;
    meta.append(this.create('span', 'attachment-size', attachment.size), this.create('span', 'attachment-state', strings[attachmentStateKey[attachment.state]]));

    const downloading = attachment.state === 'downloading';
    const action = this.create('button', 'icon-button');
    action.type = 'button';
    action.dataset.focusKey = `attachment:${attachment.id}:${downloading ? 'cancel' : 'save'}`;
    action.title = downloading ? strings.cancelDownload : strings.saveAttachment;
    action.setAttribute('aria-label', action.title);
    action.setAttribute('aria-describedby', nameId);
    action.append(this.icon(downloading ? 'cancel' : 'save'));
    action.addEventListener('click', () => {
      this.owner.post({ type: 'attachmentAction', messageId, attachmentId: attachment.id, action: downloading ? 'cancel' : 'save' });
    });

    // 預覽在主機的預覽視窗中進行（尚未下載時由主機先下載）；不能預覽的類型由那裡提供以預設程式開啟
    const preview = this.create('button', 'icon-button attachment-preview');
    preview.type = 'button';
    preview.dataset.focusKey = `attachment:${attachment.id}:preview`;
    preview.title = strings.previewAttachment;
    preview.setAttribute('aria-label', preview.title);
    preview.setAttribute('aria-describedby', nameId);
    preview.append(this.icon('preview'));
    preview.addEventListener('click', () => {
      this.owner.post({ type: 'attachmentAction', messageId, attachmentId: attachment.id, action: 'preview' });
    });

    item.append(open, meta, preview);
    if (downloading) {
      const progress = this.create('progress', 'attachment-progress');
      progress.max = 100;
      if (attachment.progress !== null) {
        progress.value = attachment.progress;
      }
      progress.setAttribute('aria-label', strings.downloading);
      progress.setAttribute('aria-describedby', nameId);
      item.append(progress);
    }
    item.append(action);
    return item;
  }
}

export class ThreadView {
  readonly env: ViewEnvironment;
  strings: StringTable = emptyStrings();
  threadId: string | null = null;
  tokens: FrameTokens;

  private readonly views = new Map<string, CardView | GroupView>();
  private order: (CardView | GroupView)[] = [];
  private rovingKey: string | null = null;
  private readonly pendingFrames = new Set<CardView>();
  private readonly loadingFrames = new Set<CardView>();
  private flushScheduled = false;
  private readonly framesByElement = new Map<HTMLIFrameElement, CardView>();
  private resizeGeneration = 0;
  private hiddenButton: HTMLButtonElement | null = null;
  /** 最後一次告知主機的有焦點的郵件；同一張卡片內移動焦點不重複告知。 */
  private reportedFocus: string | null = null;

  constructor(env: ViewEnvironment) {
    this.env = env;
    this.tokens = env.readTokens();
    env.list.addEventListener('keydown', (event) => {
      this.onKeyDown(event);
    });
    env.list.addEventListener('focusin', (event) => {
      const view = this.order.find((item) => item.rovingButton === event.target);
      if (view !== undefined && view.key !== this.rovingKey) {
        this.rovingKey = view.key;
        this.updateRoving();
      }
      this.reportFocus(this.cardContaining(event.target as Node | null));
    });
    env.hiddenBar.addEventListener('focusin', () => {
      this.reportFocus(null);
    });
  }

  post(message: PageMessage): void {
    this.env.post(message);
  }

  setStrings(strings: StringTable): void {
    this.strings = strings;
    this.env.list.setAttribute('aria-label', strings.cardList);
    if (this.hiddenButton !== null) {
      this.hiddenButton.textContent = strings.showHidden;
    }
    for (const view of this.views.values()) {
      if (view instanceof CardView) {
        view.refreshText();
      }
    }
  }

  show(message: ShowThread): void {
    if (message.threadId !== this.threadId) {
      this.clear();
      this.threadId = message.threadId;
      this.env.document.scrollingElement?.scrollTo(0, 0);
    }
    this.renderHidden(message.hidden);

    const focusIndex = this.focusedItemIndex();
    const nextKeys = new Set(message.items.map(itemKey));
    for (const [key, view] of this.views) {
      if (!nextKeys.has(key)) {
        this.discard(view);
      }
    }
    const ordered = message.items.map((item) => {
      const existing = this.views.get(itemKey(item));
      if (item.kind === 'card') {
        if (existing instanceof CardView) {
          existing.update(toCard(item));
          return existing;
        }
        const view = new CardView(this, toCard(item));
        this.views.set(view.key, view);
        return view;
      }
      if (existing instanceof GroupView) {
        existing.update(item);
        return existing;
      }
      const view = new GroupView(this, item);
      this.views.set(view.key, view);
      return view;
    });
    this.arrange(ordered);
    this.order = ordered;
    this.updateRoving();
    this.restoreFocus(focusIndex);
    for (const view of ordered) {
      if (view instanceof CardView) {
        this.syncFrame(view);
      }
    }
  }

  /** 更新一張卡片的部分欄位；卡片不存在時傳回 false。 */
  update(messageId: string, changes: CardChanges): boolean {
    const view = this.views.get(cardKey(messageId));
    if (!(view instanceof CardView)) {
      return false;
    }
    view.update({ ...view.card, ...changes });
    this.syncFrame(view);
    return true;
  }

  remove(messageId: string): boolean {
    const view = this.views.get(cardKey(messageId));
    if (!(view instanceof CardView)) {
      return false;
    }
    const focusIndex = this.focusedItemIndex();
    this.discard(view);
    this.order = this.order.filter((item) => item !== view);
    this.updateRoving();
    this.restoreFocus(focusIndex);
    return true;
  }

  /** 目前有框架的郵件，依畫面上的順序。 */
  messageFrames(): { messageId: string; frame: HTMLIFrameElement }[] {
    const frames: { messageId: string; frame: HTMLIFrameElement }[] = [];
    for (const view of this.order) {
      if (view instanceof CardView && view.frame !== null) {
        frames.push({ messageId: view.card.messageId, frame: view.frame });
      }
    }
    return frames;
  }

  scrollTo(messageId: string): boolean {
    const view = this.views.get(cardKey(messageId));
    if (view === undefined) {
      return false;
    }
    view.element.scrollIntoView({ block: 'start' });
    return true;
  }

  focus(messageId: string): boolean {
    const view = this.views.get(cardKey(messageId));
    if (view === undefined) {
      return false;
    }
    this.focusItem(view);
    return true;
  }

  clear(): void {
    for (const view of this.views.values()) {
      this.discard(view);
    }
    this.order = [];
    this.rovingKey = null;
    this.threadId = null;
    // 主機換掉內容時自己忘掉有焦點的郵件，這裡不必再告知
    this.reportedFocus = null;
    this.renderHidden(null);
  }

  /** 主題或字級改變後，以新的值重建受影響的框架文件。 */
  refreshTokens(): void {
    this.tokens = this.env.readTokens();
    for (const view of this.order) {
      if (view instanceof CardView) {
        this.syncFrame(view);
      }
    }
  }

  /** 框架元素的大小改變；寬度改變時，等寬度穩定後重建框架（框架高度只在載入時決定一次）。 */
  frameResized(frame: HTMLIFrameElement, width: number): void {
    const view = this.framesByElement.get(frame);
    if (view === undefined || Math.abs(width - view.frameWidth) < 1) {
      return;
    }
    this.resizeGeneration += 1;
    const generation = this.resizeGeneration;
    this.env.schedule(() => {
      if (generation === this.resizeGeneration) {
        this.rebuildResizedFrames();
      }
    }, resizeSettleDelay);
  }

  /** 框架開始載入新的文件：佔用一個載入的名額，直到載入完成、框架被移除或逾時。 */
  frameLoading(view: CardView): void {
    this.loadingFrames.add(view);
    const generation = view.loadGeneration;
    this.env.schedule(() => {
      if (view.loadGeneration === generation) {
        this.frameSettled(view);
      }
    }, frameLoadTimeout);
  }

  /** 框架不再載入中：釋出名額，還有等待建立的框架時排定下一批。 */
  frameSettled(view: CardView): void {
    if (this.loadingFrames.delete(view) && this.pendingFrames.size > 0) {
      this.scheduleFlush();
    }
  }

  trackFrame(frame: HTMLIFrameElement, view: CardView): void {
    this.framesByElement.set(frame, view);
    this.env.frameObserver.observe(frame);
  }

  untrackFrame(frame: HTMLIFrameElement): void {
    this.framesByElement.delete(frame);
    this.env.frameObserver.unobserve(frame);
  }

  private rebuildResizedFrames(): void {
    for (const [frame, view] of this.framesByElement) {
      if (Math.abs(frame.getBoundingClientRect().width - view.frameWidth) >= 1) {
        view.invalidateFrame();
        this.syncFrame(view);
      }
    }
  }

  private renderHidden(hidden: ShowThread['hidden']): void {
    const bar = this.env.hiddenBar;
    if (hidden === null) {
      bar.hidden = true;
      bar.replaceChildren();
      this.hiddenButton = null;
      return;
    }
    const existing = bar.firstElementChild;
    if (this.hiddenButton !== null && existing?.textContent === hidden.text) {
      // 同樣的提示：保留原本的按鈕，鍵盤焦點不受更新影響
      return;
    }
    const document = this.env.document;
    const text = document.createElement('span');
    text.className = 'hidden-text';
    text.textContent = hidden.text;
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'button';
    button.textContent = this.strings.showHidden;
    button.addEventListener('click', () => {
      this.post({ type: 'showHidden', threadId: this.threadId ?? '' });
    });
    bar.replaceChildren(text, button);
    bar.hidden = false;
    this.hiddenButton = button;
  }

  /** 依新的順序排列元素；已在正確位置的元素不移動，移動的卡片先移除框架、之後重建。 */
  private arrange(ordered: readonly (CardView | GroupView)[]): void {
    const list = this.env.list;
    let cursor = list.firstElementChild;
    for (const view of ordered) {
      if (view.element === cursor) {
        cursor = cursor.nextElementSibling;
        continue;
      }
      if (view instanceof CardView && view.element.parentElement === list) {
        this.pendingFrames.delete(view);
        view.detachFrame();
      }
      list.insertBefore(view.element, cursor);
    }
  }

  private discard(view: CardView | GroupView): void {
    if (view instanceof CardView) {
      this.pendingFrames.delete(view);
      view.removeFrame();
    }
    view.element.remove();
    this.views.delete(view.key);
    if (this.rovingKey === view.key) {
      this.rovingKey = null;
    }
  }

  private syncFrame(view: CardView): void {
    if (!view.needsFrame()) {
      this.pendingFrames.delete(view);
      view.removeFrame();
      return;
    }
    if (view.frameIsStale(this.tokens)) {
      this.pendingFrames.add(view);
      this.scheduleFlush();
    }
  }

  private scheduleFlush(): void {
    if (!this.flushScheduled) {
      this.flushScheduled = true;
      this.env.schedule(() => {
        this.flushFrames();
      }, 0);
    }
  }

  /**
   * 建立或重建一批框架：先插入這批框架，再一次強制排版並記下寬度，最後才指定框架文件。
   * 每批只處理離可見範圍最近的幾個，而且同時載入中的框架有上限，其餘留到之後的工作，讓受信任頁面在大型討論串中仍能回應。
   */
  private flushFrames(): void {
    this.flushScheduled = false;
    for (const view of this.pendingFrames) {
      if (!view.needsFrame()) {
        this.pendingFrames.delete(view);
      }
    }
    const capacity = Math.min(framesPerSlice, maxLoadingFrames - this.loadingFrames.size);
    if (capacity <= 0) {
      // 載入中的框架完成時會再排定
      return;
    }
    const batch = this.nearestPending(capacity);
    for (const view of batch) {
      this.pendingFrames.delete(view);
      view.insertFrame();
    }
    for (const view of batch) {
      view.measureFrame();
    }
    for (const view of batch) {
      view.assignFrame(this.tokens);
    }
    if (this.pendingFrames.size > 0) {
      this.scheduleFlush();
    }
  }

  private nearestPending(count: number): CardView[] {
    const viewport = this.env.document.documentElement.clientHeight;
    return [...this.pendingFrames]
      .map((view) => {
        const rect = view.element.getBoundingClientRect();
        const distance = rect.bottom < 0 ? -rect.bottom : rect.top > viewport ? rect.top - viewport : 0;
        return { view, distance };
      })
      .sort((a, b) => a.distance - b.distance)
      .slice(0, count)
      .map((entry) => entry.view);
  }

  /** 包含這個節點的卡片的郵件識別碼；節點在摺疊群組或卡片以外時為 null。 */
  private cardContaining(node: Node | null): string | null {
    const view = this.order.find((item) => item.element.contains(node));
    return view instanceof CardView ? view.card.messageId : null;
  }

  /**
   * 告知主機哪一封郵件有焦點：逐封的命令（回覆這封、將這封標為未讀等）作用在它。
   * 點擊卡片內的按鈕也會先移動焦點，所以主機在收到卡片的動作之前已經知道是哪一封。
   */
  private reportFocus(messageId: string | null): void {
    if (messageId !== this.reportedFocus) {
      this.reportedFocus = messageId;
      this.post({ type: 'cardFocused', messageId });
    }
  }

  private updateRoving(): void {
    if (this.rovingKey === null || !this.views.has(this.rovingKey)) {
      this.rovingKey = this.order[0]?.key ?? null;
    }
    for (const view of this.order) {
      view.rovingButton.tabIndex = view.key === this.rovingKey ? 0 : -1;
    }
  }

  /** 鍵盤焦點所在的項目在清單中的位置；焦點不在任何項目中時為 -1。 */
  private focusedItemIndex(): number {
    const active = this.env.document.activeElement;
    return active === null ? -1 : this.order.findIndex((view) => view.element.contains(active));
  }

  /** 焦點原本所在的項目被移除時，把焦點移到原位置上的項目（沒有時是最後一個）。 */
  private restoreFocus(previousIndex: number): void {
    if (previousIndex < 0 || this.focusedItemIndex() >= 0) {
      return;
    }
    const target = this.order[Math.min(previousIndex, this.order.length - 1)];
    if (target !== undefined) {
      this.focusItem(target);
    }
  }

  private focusItem(view: CardView | GroupView): void {
    this.rovingKey = view.key;
    this.updateRoving();
    view.rovingButton.focus();
  }

  private onKeyDown(event: KeyboardEvent): void {
    const index = this.order.findIndex((view) => view.rovingButton === event.target);
    if (index < 0) {
      return;
    }
    const last = this.order.length - 1;
    const targets: Readonly<Record<string, number>> = {
      ArrowDown: Math.min(index + 1, last),
      ArrowUp: Math.max(index - 1, 0),
      Home: 0,
      End: last,
    };
    const next = targets[event.key];
    if (next === undefined) {
      return;
    }
    event.preventDefault();
    const target = this.order[next];
    if (target !== undefined) {
      this.focusItem(target);
    }
  }
}
