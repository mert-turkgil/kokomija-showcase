// One article in the admin (Views/AdminBlog/Form). Text boxes marked data-rich become the CKEditor; when the editor
// can't load they stay plain text boxes, so the article can still be written and saved.
kk.run('blog-form', root => {
    if (!window.CKEDITOR) return;

    const { ClassicEditor, Essentials, Paragraph, Bold, Italic, Underline, Link, List, BlockQuote, Heading, Image,
        ImageToolbar, ImageCaption, ImageStyle, ImageResize, ImageUpload, SimpleUploadAdapter, Table, TableToolbar,
        MediaEmbed, Indent, Alignment, HorizontalLine, RemoveFormat, Autoformat } = window.CKEDITOR;

    const token = root.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    const language = root.dataset.language;
    const config = {
        licenseKey: root.dataset.license,
        language: language === 'pl' ? 'pl' : 'en',
        translations: language === 'pl' && window.CKEDITOR_TRANSLATIONS ? [window.CKEDITOR_TRANSLATIONS] : undefined,
        plugins: [Essentials, Paragraph, Bold, Italic, Underline, Link, List, BlockQuote, Heading, Image, ImageToolbar,
            ImageCaption, ImageStyle, ImageResize, ImageUpload, SimpleUploadAdapter, Table, TableToolbar, MediaEmbed,
            Indent, Alignment, HorizontalLine, RemoveFormat, Autoformat],
        toolbar: {
            items: ['heading', '|', 'bold', 'italic', 'underline', '|', 'link', 'uploadImage', 'mediaEmbed', 'insertTable',
                'blockQuote', '|', 'bulletedList', 'numberedList', '|', 'alignment', 'horizontalLine', 'removeFormat', '|',
                'undo', 'redo']
        },
        heading: {
            // Articles start at h2: the page's h1 is the title
            options: [
                { model: 'paragraph', title: 'Paragraph', class: 'ck-heading_paragraph' },
                { model: 'heading2', view: 'h2', title: 'Heading 2', class: 'ck-heading_heading2' },
                { model: 'heading3', view: 'h3', title: 'Heading 3', class: 'ck-heading_heading3' }
            ]
        },
        image: { toolbar: ['imageTextAlternative', 'toggleImageCaption', '|', 'imageStyle:inline', 'imageStyle:block'] },
        table: { contentToolbar: ['tableColumn', 'tableRow', 'mergeTableCells'] },
        simpleUpload: {
            uploadUrl: root.dataset.uploadUrl,
            withCredentials: true,
            headers: { RequestVerificationToken: token }
        }
    };

    const editors = [];
    root.querySelectorAll('textarea[data-rich]').forEach(area => {
        ClassicEditor.create(area, config).then(editor => {
            editors.push({ editor, area });
            // The unsaved-changes guard listens to the form
            editor.model.document.on('change:data', () => area.dispatchEvent(new Event('input', { bubbles: true })));
        }).catch(error => console.error('Editor did not start', error));
    });

    root.addEventListener('submit', () => {
        editors.forEach(({ editor, area }) => { area.value = editor.getData(); });
    });
}, { when: '[data-blog-form]' });
