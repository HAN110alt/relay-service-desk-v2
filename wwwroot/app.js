/* Relay 内部服务台前端：Vue 3 全局构建，无打包步骤。 */
const { createApp } = Vue;

createApp({
  data() {
    return {
      authReady: false,
      token: "",
      user: null,
      loginForm: { username: "requester", password: "demo1234" },
      loginError: "",
      loggingIn: false,
      demoAccounts: [
        { username: "requester", label: "申请人", hint: "只看自己的工单" },
        { username: "agent1", label: "客服 A", hint: "可接单、办结、重开" },
        { username: "agent2", label: "客服 B", hint: "和客服 A 并发演示" },
        { username: "admin", label: "管理员", hint: "可重开、查看全局审计" },
      ],
      error: "",
      stats: { total: 0, waiting: 0, inProgress: 0, resolved: 0, byTeam: {} },
      tickets: [],
      total: 0,
      page: 1,
      pageSize: 8,
      loadingTickets: false,
      filters: { stage: "", team: "", priority: "", mine: false, q: "" },
      knowledgeQuery: "",
      articles: [],
      knowledgeSearched: false,
      showCreate: false,
      newTicket: { title: "", description: "", team: "仓储", priority: "normal" },
      createKey: "",
      createError: "",
      creating: false,
      showDetail: false,
      selected: null,
      events: [],
      detailError: "",
      acting: false,
      showAudit: false,
      audit: { items: [], total: 0, page: 1, pageSize: 10 },
    };
  },
  computed: {
    isAgent() {
      return !!this.user && this.user.role !== "requester";
    },
    isAdmin() {
      return !!this.user && this.user.role === "admin";
    },
    pageCount() {
      return Math.max(1, Math.ceil(this.total / this.pageSize));
    },
    hasActions() {
      return this.canAct("claim") || this.canAct("resolve") || this.canAct("reopen");
    },
  },
  mounted() {
    this.restore();
  },
  methods: {
    generateKey() {
      if (window.crypto && window.crypto.randomUUID) return window.crypto.randomUUID();
      return `relay-${Date.now()}-${Math.random().toString(16).slice(2)}`;
    },
    regenerateKey() {
      if (this.showCreate) this.createKey = this.generateKey();
    },
    async api(path, options = {}) {
      const headers = { ...(options.headers || {}) };
      if (this.token) headers.Authorization = `Bearer ${this.token}`;
      if (options.body !== undefined) headers["Content-Type"] = "application/json";
      const response = await fetch(path, {
        method: options.method || "GET",
        headers,
        body: options.body === undefined ? undefined : JSON.stringify(options.body),
      });
      const text = await response.text();
      let data = null;
      try {
        data = text ? JSON.parse(text) : null;
      } catch {
        data = text;
      }
      if (!response.ok) {
        const error = new Error((data && data.error) || `请求失败 (${response.status})`);
        error.status = response.status;
        throw error;
      }
      return data;
    },
    handleError(error, target = "error") {
      if (error && error.status === 401) {
        this.clearSession();
        this.authReady = true;
        this.loginError = "登录已过期，请重新登录";
        return;
      }
      this[target] = error.message || String(error);
    },
    clearSession() {
      this.token = "";
      this.user = null;
      sessionStorage.removeItem("relay_token");
      this.tickets = [];
      this.total = 0;
      this.page = 1;
      this.stats = { total: 0, waiting: 0, inProgress: 0, resolved: 0, byTeam: {} };
      this.filteredReset();
      this.selected = null;
      this.events = [];
      this.showDetail = false;
      this.showCreate = false;
      this.showAudit = false;
      this.detailError = "";
      this.createError = "";
      this.error = "";
      this.loginError = "";
      this.articles = [];
      this.knowledgeSearched = false;
    },
    filteredReset() {
      this.filters = { stage: "", team: "", priority: "", mine: false, q: "" };
    },
    async restore() {
      const saved = sessionStorage.getItem("relay_token");
      if (!saved) {
        this.authReady = true;
        return;
      }
      this.token = saved;
      try {
        this.user = await this.api("/api/auth/me");
        this.authReady = true;
        await this.loadApp();
      } catch (error) {
        this.clearSession();
        this.authReady = true;
        this.loginError = "登录已过期，请重新登录";
      }
    },
    async login() {
      this.loginError = "";
      if (!this.loginForm.username || !this.loginForm.password) {
        this.loginError = "请输入用户名和密码";
        return;
      }
      this.loggingIn = true;
      try {
        const data = await this.api("/api/auth/login", {
          method: "POST",
          body: this.loginForm,
        });
        this.token = data.token;
        this.user = data.user;
        sessionStorage.setItem("relay_token", data.token);
        await this.loadApp();
      } catch (error) {
        this.loginError = error.message || "登录失败";
      } finally {
        this.loggingIn = false;
      }
    },
    async logout() {
      try {
        await this.api("/api/auth/logout", { method: "POST" });
      } catch {
        // 退出时即使请求失败，也清掉本地登录状态。
      }
      this.clearSession();
      this.loginForm = { username: "requester", password: "demo1234" };
    },
    fillAccount(username) {
      this.loginForm = { username, password: "demo1234" };
      this.loginError = "";
    },
    async loadApp() {
      this.error = "";
      await Promise.all([this.loadStats(), this.loadTickets(1)]);
    },
    async loadStats() {
      try {
        this.stats = await this.api("/api/stats");
      } catch (error) {
        this.handleError(error);
      }
    },
    async loadTickets(page = 1) {
      this.error = "";
      this.loadingTickets = true;
      this.tickets = [];
      try {
        const params = new URLSearchParams();
        Object.entries(this.filters).forEach(([key, value]) => {
          if (value !== "" && value !== null && value !== undefined) params.set(key, value);
        });
        params.set("page", page);
        params.set("pageSize", this.pageSize);
        const data = await this.api("/api/tickets?" + params.toString());
        this.tickets = data.items;
        this.total = data.total;
        this.page = data.page;
      } catch (error) {
        this.handleError(error);
      } finally {
        this.loadingTickets = false;
      }
    },
    applyFilters() {
      return this.loadTickets(1);
    },
    resetFilters() {
      this.filteredReset();
      return this.loadTickets(1);
    },
    changePage(delta) {
      const next = this.page + delta;
      if (next < 1 || next > this.pageCount) return;
      return this.loadTickets(next);
    },
    openCreate() {
      this.newTicket = { title: "", description: "", team: "仓储", priority: "normal" };
      this.createError = "";
      this.createKey = this.generateKey();
      this.showCreate = true;
    },
    async createTicket() {
      this.createError = "";
      const title = this.newTicket.title.trim();
      if (title.length < 4 || title.length > 120) {
        this.createError = "标题长度需为 4-120 个字符";
        return;
      }
      if (this.creating) return;
      this.creating = true;
      try {
        const created = await this.api("/api/tickets", {
          method: "POST",
          headers: { "Idempotency-Key": this.createKey },
          body: this.newTicket,
        });
        this.showCreate = false;
        await Promise.all([this.loadTickets(1), this.loadStats()]);
        await this.openDetail(created);
      } catch (error) {
        this.createError = error.message || "创建失败";
        if (error.status === 401) this.handleError(error);
      } finally {
        this.creating = false;
      }
    },
    async openDetail(ticket) {
      this.selected = ticket;
      this.events = [];
      this.detailError = "";
      this.showDetail = true;
      await this.loadEvents(ticket.id);
    },
    async loadEvents(ticketId) {
      try {
        this.events = await this.api(`/api/tickets/${ticketId}/events`);
      } catch (error) {
        this.detailError = error.message || "处理记录加载失败";
        if (error.status === 401) this.handleError(error);
      }
    },
    closeDetail() {
      this.showDetail = false;
      this.selected = null;
      this.events = [];
      this.detailError = "";
    },
    canAct(action) {
      if (!this.selected || !this.user || this.user.role === "requester") return false;
      if (action === "claim") return this.selected.stage === 0;
      if (action === "resolve") {
        return this.selected.stage === 1
          && (this.user.role === "admin" || this.selected.assigneeId === this.user.id);
      }
      if (action === "reopen") return this.selected.stage === 2;
      return false;
    },
    async refreshSelected() {
      if (!this.selected) return;
      try {
        this.selected = await this.api(`/api/tickets/${this.selected.id}`);
        await this.loadEvents(this.selected.id);
      } catch (error) {
        this.detailError = error.message || "刷新失败";
      }
    },
    async act(action) {
      if (!this.selected || this.acting) return;
      this.acting = true;
      this.detailError = "";
      try {
        const updated = await this.api(`/api/tickets/${this.selected.id}/actions`, {
          method: "POST",
          body: { action, version: this.selected.version },
        });
        this.selected = updated;
        await this.loadEvents(updated.id);
        await Promise.all([this.loadTickets(this.page), this.loadStats()]);
      } catch (error) {
        this.detailError = error.message || "操作失败";
        if (error.status === 401) {
          this.handleError(error);
          return;
        }
        await this.refreshSelected();
        await Promise.all([this.loadTickets(this.page), this.loadStats()]);
      } finally {
        this.acting = false;
      }
    },
    async loadKnowledge() {
      this.error = "";
      try {
        const suffix = this.knowledgeQuery ? "?q=" + encodeURIComponent(this.knowledgeQuery) : "";
        this.articles = await this.api("/api/knowledge" + suffix);
        this.knowledgeSearched = true;
      } catch (error) {
        this.handleError(error);
      }
    },
    async loadAudit(page = 1) {
      this.error = "";
      try {
        this.audit = await this.api(`/api/audit?page=${page}&pageSize=10`);
        this.showAudit = true;
      } catch (error) {
        this.handleError(error);
      }
    },
    async exportCsv() {
      this.error = "";
      try {
        const params = new URLSearchParams();
        Object.entries(this.filters).forEach(([key, value]) => {
          if (value !== "" && value !== null && value !== undefined) params.set(key, value);
        });
        const response = await fetch("/api/tickets/export.csv?" + params.toString(), {
          headers: { Authorization: `Bearer ${this.token}` },
        });
        if (!response.ok) {
          const data = await response.json().catch(() => ({}));
          const error = new Error(data.error || "导出失败");
          error.status = response.status;
          throw error;
        }
        const blob = await response.blob();
        const url = URL.createObjectURL(blob);
        const link = document.createElement("a");
        link.href = url;
        link.download = "relay-tickets.csv";
        document.body.appendChild(link);
        link.click();
        link.remove();
        URL.revokeObjectURL(url);
      } catch (error) {
        if (error.status === 401) this.handleError(error);
        else this.error = error.message || "导出失败";
      }
    },
    formatTime(value) {
      if (!value) return "";
      const date = new Date(value);
      return Number.isNaN(date.getTime()) ? value : date.toLocaleString("zh-CN", { hour12: false });
    },
    stageLabel(stage) {
      return { 0: "待接单", 1: "处理中", 2: "已办结" }[stage] ?? String(stage);
    },
    priorityLabel(priority) {
      return { low: "低", normal: "普通", high: "高" }[priority] ?? priority;
    },
    roleLabel(role) {
      return { requester: "申请人", agent: "客服", admin: "管理员" }[role] ?? role;
    },
    actionLabel(action) {
      return { created: "创建工单", claim: "接单", resolve: "办结", reopen: "重开" }[action] ?? action;
    },
    statusClass(stage) {
      return { 0: "waiting", 1: "progress", 2: "done" }[stage] ?? "";
    },
  },
}).mount("#app");
