const uploadForm = document.querySelector("#upload-form");
const uploadResult = document.querySelector("#upload-result");
const reportsForm = document.querySelector("#reports-form");
const reportAssignment = document.querySelector("#report-assignment");
const reportsStatus = document.querySelector("#reports-status");
const reports = document.querySelector("#reports");
const dateFormat = new Intl.DateTimeFormat("ru", { dateStyle: "short", timeStyle: "short" });
const statusLabels = { passed: "Успешно", failed: "Не прошла", pending: "Ожидает проверки" };
let reportRequest = 0;

function node(tag, value = "", className = "") {
    const element = document.createElement(tag);
    element.textContent = value;
    if (className) element.className = className;
    return element;
}

async function request(path, options) {
    const response = await fetch(path, options);
    const data = await response.json();
    if (!response.ok) {
        const error = new Error(data.title || "Запрос не выполнен.");
        error.problem = data;
        throw error;
    }
    return data;
}

function showUpload(message, isError = false, retryUrl = null) {
    uploadResult.replaceChildren(node("p", message, isError ? "error" : ""));
    if (retryUrl) uploadResult.append(retryButton(retryUrl));
}

function retryButton(path) {
    const button = node("button", "Повторить анализ", "secondary");
    button.type = "button";
    button.addEventListener("click", async () => {
        button.disabled = true;
        try {
            const result = await request(path, { method: "POST" });
            showUpload(`Сдача ${result.submission.id} · ${statusLabels[result.status]}.`);
            await loadReports();
        } catch (error) {
            showUpload(error.message, true, error.problem?.retryUrl);
        } finally {
            button.disabled = false;
        }
    });
    return button;
}

function renderSummary(summary) {
    const counts = node("ul", "", "counts");
    for (const [label, count] of [
        ["Сдач", summary.total], ["Успешно", summary.passed],
        ["Не прошли", summary.failed], ["Ожидают проверки", summary.pending],
    ]) {
        counts.append(node("li", `${label} · ${count}`));
    }
    reports.append(counts);
    if (!summary.results.length) {
        reports.append(node("p", "По этому заданию пока нет сдач."));
        return;
    }

    const wrapper = node("div", "", "table-wrap");
    const table = node("table");
    // Keep table semantics when narrow screens display each row as a card.
    table.setAttribute("role", "table");
    const header = table.createTHead().insertRow();
    for (const label of ["Студент", "Файл", "Время сдачи", "Статус проверки", "Отчёт"]) {
        const cell = node("th", label);
        cell.scope = "col";
        header.append(cell);
    }
    const rows = table.createTBody();
    rows.setAttribute("role", "rowgroup");
    for (const result of summary.results) {
        const { submission, report, status } = result;
        const row = rows.insertRow();
        row.setAttribute("role", "row");
        row.insertCell().textContent = submission.student;
        const artifact = node("a", submission.fileName);
        artifact.href = `/submissions/${submission.id}/artifact`;
        row.insertCell().append(artifact);
        const time = node("time", dateFormat.format(new Date(submission.submittedAt)));
        time.dateTime = submission.submittedAt;
        row.insertCell().append(time);
        row.insertCell().append(node("span", statusLabels[status], `status ${status}`));
        const action = row.insertCell();
        if (!report) {
            action.append(retryButton(`/submissions/${submission.id}/analysis`));
            continue;
        }

        const details = node("details");
        details.append(node("summary", "Показать проверки"));
        const checks = node("ul");
        for (const check of report.checks) {
            checks.append(node("li", `${check.passed ? "✓" : "✗"} ${check.name}. ${check.detail}`));
        }
        details.append(checks);
        action.append(details);
    }
    wrapper.append(table);
    reports.append(wrapper);
}

async function loadReports() {
    const currentRequest = ++reportRequest;
    reports.replaceChildren();
    reportsStatus.className = "message";
    reportsStatus.textContent = "Загружаем отчёты…";
    try {
        const assignment = encodeURIComponent(reportAssignment.value.trim());
        const summary = await request(`/assignments/${assignment}/reports`);
        if (currentRequest !== reportRequest) return;
        reportsStatus.textContent = "";
        renderSummary(summary);
    } catch (error) {
        if (currentRequest !== reportRequest) return;
        reportsStatus.className = "message error";
        reportsStatus.textContent = error.message;
    }
}

uploadForm.addEventListener("submit", async (event) => {
    event.preventDefault();
    const values = new FormData(uploadForm);
    const button = uploadForm.querySelector("button");
    button.disabled = true;
    showUpload("Загружаем файл и ждём результат…");
    try {
        const result = await request("/submissions", { method: "POST", body: values });
        showUpload(`Сдача ${result.submission.id} · ${statusLabels[result.status]}.`);
        uploadForm.elements.file.value = "";
        reportAssignment.value = result.submission.assignmentId;
        await loadReports();
    } catch (error) {
        const problem = error.problem;
        const id = problem?.submissionId ? ` ID сдачи: ${problem.submissionId}.` : "";
        showUpload(`${error.message} ${problem?.detail || ""}${id}`, true, problem?.retryUrl);
    } finally {
        button.disabled = false;
    }
});

reportsForm.addEventListener("submit", (event) => {
    event.preventDefault();
    loadReports();
});
loadReports();
