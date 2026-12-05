// jquery.validate.unobtrusive still calls two helpers jQuery 4 removed. Load between jQuery and the validation library.
jQuery.parseJSON = JSON.parse;
jQuery.isFunction = value => typeof value === 'function';
