namespace Kokomija
{
    /// <summary>
    /// How wide each kind of photo shows, as the <c>sizes</c> of a kk-photo tag (PhotoTagHelper): the browser picks the smallest
    /// WebP size that covers it at the screen's pixel density. Each value follows a layout in the SCSS named beside it; a change
    /// there changes it here. A value a little too large costs some bytes, one too small a blurred photo.
    /// </summary>
    public static class PhotoLayouts
    {
        /// <summary>Product cards (components/_product-card.scss on the listing, home and product-page grids): two a row on
        /// phones, three from md, four of at most 320 px from xxl.</summary>
        public const string Card = "(min-width: 1440px) 320px, (min-width: 768px) 33vw, 50vw";

        /// <summary>The product page's gallery (pages/_product-page.scss, .pp-gallery): the screen's width on phones, then 1.1 of
        /// 2.1 shares of the container from lg.</summary>
        public const string Gallery = "(min-width: 1320px) 680px, (min-width: 992px) 52vw, 100vw";

        /// <summary>The gallery's thumbnails (.pp-gallery__thumb, 4.5rem).</summary>
        public const string Thumb = "72px";

        /// <summary>A home door's framed photo (pages/_home.scss, .door__media): a bay as wide as the screen on phones, half of it
        /// from md. The frame sizes itself from the photo, so this is the bay's width, never less.</summary>
        public const string Door = "(min-width: 768px) 50vw, 100vw";

        /// <summary>The width a door's photo is drawn at inside the 3D wardrobe (js/fabric-rail.js).</summary>
        public const int DoorTexture = 1280;

        /// <summary>Blog cards (pages/_blog.scss, .blog__grid): one a row, two from sm, three of about 420 px from lg.</summary>
        public const string BlogCard = "(min-width: 992px) 420px, (min-width: 576px) 50vw, 100vw";

        /// <summary>The newest article on the blog page (.blog-lead): 1.3 of 2.3 shares from md.</summary>
        public const string BlogLead = "(min-width: 1320px) 740px, (min-width: 768px) 57vw, 100vw";

        /// <summary>An article's opening photo, in the reading column (--article-column: 42rem).</summary>
        public const string Article = "(min-width: 736px) 672px, 100vw";

        /// <summary>A home banner slide (components/_campaign.scss): the container's width.</summary>
        public const string Campaign = "(min-width: 1320px) 1320px, 100vw";

        /// <summary>A cart line's photo (pages/_cart.scss, .cart-line__media, 96 px).</summary>
        public const string CartLine = "96px";

        /// <summary>An order line's photo (the account's order page and the thank-you page, 56 px).</summary>
        public const string OrderLine = "56px";
    }
}
